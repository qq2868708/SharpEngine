using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SharpEngine.ComponentGeneration;

[Generator]
public sealed class UiControllerBehaviorGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor InvalidBindWidget = new(
        "SEUICTRL001",
        "Invalid UI BindWidget slot",
        "{0}",
        "SharpEngine",
        DiagnosticSeverity.Error,
        true);

    private static readonly DiagnosticDescriptor InvalidBindController = new(
        "SEUICTRL002",
        "Invalid UI BindController slot",
        "{0}",
        "SharpEngine",
        DiagnosticSeverity.Error,
        true);

    private static readonly DiagnosticDescriptor InvalidBindAnimation = new(
        "SEUICTRL003",
        "Invalid UI BindAnimation slot",
        "{0}",
        "SharpEngine",
        DiagnosticSeverity.Error,
        true);

    private sealed record GeneratedRegistration(
        string FullTypeName,
        bool IsController);

    private sealed record SlotBindingMember(
        string MemberName,
        ITypeSymbol MemberType,
        bool IsNullable);

    private sealed record UiPropertyMember(
        string BindingName,
        string PropertyName,
        ITypeSymbol PropertyType,
        bool CanRead,
        bool CanWrite);

    public void Initialize(IncrementalGeneratorInitializationContext Context)
    {
        var Candidates = Context.SyntaxProvider
            .CreateSyntaxProvider(
                (Node, _) => Node is ClassDeclarationSyntax,
                (SyntaxContext, _) => SyntaxContext.SemanticModel.GetDeclaredSymbol((ClassDeclarationSyntax)SyntaxContext.Node) as INamedTypeSymbol)
            .Where(Symbol => Symbol is not null &&
                (FindAttr(Symbol, "UiController") is not null || FindAttr(Symbol, "UiBehavior") is not null))
            .Collect();

        Context.RegisterSourceOutput(
            Context.CompilationProvider.Combine(Candidates),
            (ProdContext, Pair) => GenerateAll(ProdContext, Pair.Left, Pair.Right));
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

        var UiWidgetType = Compilation.GetTypeByMetadataName("SharpEngine.UI.UiWidget");
        var UiControllerBaseType = Compilation.GetTypeByMetadataName("SharpEngine.UI.UiControllerBase");
        var UiBehaviorBaseType = Compilation.GetTypeByMetadataName("SharpEngine.UI.UiBehaviorBase");
        var UiAnimationHandleType = Compilation.GetTypeByMetadataName("SharpEngine.UI.UiAnimationHandle");
        if (UiWidgetType is null || UiControllerBaseType is null || UiBehaviorBaseType is null)
        {
            return;
        }

        var Registrations = new List<GeneratedRegistration>();
        foreach (var Type in Types)
        {
            var HasControllerAttr = FindAttr(Type, "UiController") is not null;
            var HasBehaviorAttr = FindAttr(Type, "UiBehavior") is not null;
            var IsController = HasControllerAttr && DerivesFrom(Type, UiControllerBaseType);
            var IsBehavior = HasBehaviorAttr && DerivesFrom(Type, UiBehaviorBaseType);

            var FailedValidation = false;
            var WidgetSlots = new List<SlotBindingMember>();
            var ControllerSlots = new List<SlotBindingMember>();
            var AnimationSlots = new List<SlotBindingMember>();
            var Properties = new List<UiPropertyMember>();

            var BaseStop = IsController ? UiControllerBaseType : UiBehaviorBaseType;
            CollectMembers(
                Type,
                BaseStop,
                UiWidgetType,
                UiControllerBaseType,
                UiAnimationHandleType,
                IsController,
                WidgetSlots,
                ControllerSlots,
                AnimationSlots,
                Properties,
                (Descriptor, Member, Msg) =>
                {
                    FailedValidation = true;
                    Context.ReportDiagnostic(Diagnostic.Create(
                        Descriptor,
                        Member.Locations.FirstOrDefault(),
                        Msg));
                });

            if (FailedValidation || Type.IsAbstract || Type.IsGenericType || Type.ContainingType is not null)
            {
                continue;
            }
            if (!IsController && !IsBehavior)
            {
                continue;
            }

            var IsPartial = Type.DeclaringSyntaxReferences.All(Reference =>
                Reference.GetSyntax() is ClassDeclarationSyntax Syntax &&
                Syntax.Modifiers.Any(SyntaxKind.PartialKeyword));
            if (!IsPartial)
            {
                continue;
            }

            var HasAccessibleCtor = Type.InstanceConstructors.Any(Ctor =>
                Ctor.Parameters.Length == 0 &&
                (Ctor.DeclaredAccessibility == Accessibility.Public ||
                 Ctor.DeclaredAccessibility == Accessibility.Internal));
            if (!HasAccessibleCtor)
            {
                continue;
            }

            var SourceText = EmitPartialClass(
                Type,
                IsController,
                WidgetSlots,
                ControllerSlots,
                AnimationSlots,
                Properties);
            var HintName = Type.ToDisplayString().Replace('.', '_') + ".UiGenerated.g.cs";
            Context.AddSource(HintName, SourceText);
            Registrations.Add(new GeneratedRegistration(FullTypeName(Type), IsController));
        }

        if (Registrations.Count > 0)
        {
            EmitModuleInitializer(Context, Compilation, Registrations);
        }
    }

    private static void CollectMembers(
        INamedTypeSymbol LeafType,
        INamedTypeSymbol BaseStopType,
        INamedTypeSymbol UiWidgetType,
        INamedTypeSymbol UiControllerBaseType,
        INamedTypeSymbol? UiAnimationHandleType,
        bool CollectControllerSlots,
        List<SlotBindingMember> WidgetSlots,
        List<SlotBindingMember> ControllerSlots,
        List<SlotBindingMember> AnimationSlots,
        List<UiPropertyMember> Properties,
        Action<DiagnosticDescriptor, ISymbol, string> ReportError)
    {
        var SeenBindMembers = new HashSet<string>(StringComparer.Ordinal);
        var SeenPropNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var Cursor = LeafType;
             Cursor is not null &&
             !SymbolEqualityComparer.Default.Equals(Cursor, BaseStopType) &&
             Cursor.SpecialType != SpecialType.System_Object;
             Cursor = Cursor.BaseType)
        {
            var IncludePrivate = SymbolEqualityComparer.Default.Equals(Cursor, LeafType);
            foreach (var Member in Cursor.GetMembers())
            {
                if (!IncludePrivate && Member.DeclaredAccessibility == Accessibility.Private)
                {
                    continue;
                }
                if (Member.IsStatic)
                {
                    continue;
                }

                if (Member is IFieldSymbol Field)
                {
                    if (!SeenBindMembers.Add("F:" + Field.Name))
                    {
                        continue;
                    }
                    if (CollectControllerSlots)
                    {
                        InspectSlotAttributes(
                            Field,
                            Field.Name,
                            Field.Type,
                            IsWritable: !Field.IsReadOnly && !Field.IsConst,
                            UiWidgetType,
                            UiControllerBaseType,
                            UiAnimationHandleType,
                            WidgetSlots,
                            ControllerSlots,
                            AnimationSlots,
                            ReportError);
                    }
                }
                else if (Member is IPropertySymbol Prop && Prop.Parameters.Length == 0)
                {
                    if (SeenBindMembers.Add("P:" + Prop.Name) && CollectControllerSlots)
                    {
                        var Writable = Prop.SetMethod is not null &&
                            (IncludePrivate || Prop.SetMethod.DeclaredAccessibility != Accessibility.Private);
                        InspectSlotAttributes(
                            Prop,
                            Prop.Name,
                            Prop.Type,
                            Writable,
                            UiWidgetType,
                            UiControllerBaseType,
                            UiAnimationHandleType,
                            WidgetSlots,
                            ControllerSlots,
                            AnimationSlots,
                            ReportError);
                    }

                    if (Prop.DeclaredAccessibility == Accessibility.Public &&
                        FindAttr(Prop, "UiIgnore") is null)
                    {
                        var PropAttr = FindAttr(Prop, "UiProperty");
                        if (PropAttr is not null)
                        {
                            var BindingName = ResolvePropertyBindingName(Prop, PropAttr);
                            if (SeenPropNames.Add(BindingName))
                            {
                                var CanRead = Prop.GetMethod is not null && Prop.GetMethod.DeclaredAccessibility == Accessibility.Public;
                                var CanWrite = Prop.SetMethod is not null && Prop.SetMethod.DeclaredAccessibility == Accessibility.Public;
                                Properties.Add(new UiPropertyMember(BindingName, Prop.Name, Prop.Type, CanRead, CanWrite));
                            }
                        }
                    }
                }
            }
        }
    }

    private static void InspectSlotAttributes(
        ISymbol Member,
        string MemberName,
        ITypeSymbol MemberType,
        bool IsWritable,
        INamedTypeSymbol UiWidgetType,
        INamedTypeSymbol UiControllerBaseType,
        INamedTypeSymbol? UiAnimationHandleType,
        List<SlotBindingMember> WidgetSlots,
        List<SlotBindingMember> ControllerSlots,
        List<SlotBindingMember> AnimationSlots,
        Action<DiagnosticDescriptor, ISymbol, string> ReportError)
    {
        if (FindAttr(Member, "UiBindWidget") is not null)
        {
            if (!DerivesFrom(MemberType, UiWidgetType))
            {
                ReportError(
                    InvalidBindWidget,
                    Member,
                    $"[UiBindWidget] member '{MemberName}' has type '{MemberType.ToDisplayString()}' which does not derive from SharpEngine.UI.UiWidget.");
            }
            else if (IsWritable)
            {
                WidgetSlots.Add(new SlotBindingMember(
                    MemberName,
                    MemberType,
                    MemberType.NullableAnnotation != NullableAnnotation.NotAnnotated));
            }
        }

        if (FindAttr(Member, "UiBindController") is not null)
        {
            if (!DerivesFrom(MemberType, UiControllerBaseType))
            {
                ReportError(
                    InvalidBindController,
                    Member,
                    $"[UiBindController] member '{MemberName}' has type '{MemberType.ToDisplayString()}' which does not derive from SharpEngine.UI.UiControllerBase.");
            }
            else if (IsWritable)
            {
                ControllerSlots.Add(new SlotBindingMember(
                    MemberName,
                    MemberType,
                    MemberType.NullableAnnotation != NullableAnnotation.NotAnnotated));
            }
        }

        if (FindAttr(Member, "UiBindAnimation") is not null && UiAnimationHandleType is not null)
        {
            var NonNull = MemberType.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            if (!SymbolEqualityComparer.Default.Equals(NonNull, UiAnimationHandleType))
            {
                ReportError(
                    InvalidBindAnimation,
                    Member,
                    $"[UiBindAnimation] member '{MemberName}' has type '{MemberType.ToDisplayString()}' which must be SharpEngine.UI.UiAnimationHandle.");
            }
            else if (IsWritable)
            {
                AnimationSlots.Add(new SlotBindingMember(
                    MemberName,
                    MemberType,
                    MemberType.NullableAnnotation != NullableAnnotation.NotAnnotated));
            }
        }
    }

    private static string EmitPartialClass(
        INamedTypeSymbol Type,
        bool IsController,
        List<SlotBindingMember> WidgetSlots,
        List<SlotBindingMember> ControllerSlots,
        List<SlotBindingMember> AnimationSlots,
        List<UiPropertyMember> Properties)
    {
        var Sb = new StringBuilder();
        Sb.AppendLine("// <auto-generated/>");
        Sb.AppendLine("#nullable enable");
        Sb.AppendLine("#pragma warning disable CS8601");
        if (!Type.ContainingNamespace.IsGlobalNamespace)
        {
            Sb.Append("namespace ").Append(Type.ContainingNamespace.ToDisplayString()).AppendLine(";");
            Sb.AppendLine();
        }

        var InterfaceName = IsController
            ? "global::SharpEngine.UI.IUiGeneratedController"
            : "global::SharpEngine.UI.IUiGeneratedBehavior";
        Sb.Append("partial class ").Append(Type.Name).Append(" : ").AppendLine(InterfaceName);
        Sb.AppendLine("{");

        if (IsController)
        {
            Sb.AppendLine("    bool global::SharpEngine.UI.IUiGeneratedController.TryAssignWidgetSlot(string MemberName, global::SharpEngine.UI.UiWidget? Widget)");
            Sb.AppendLine("    {");
            Sb.AppendLine("        switch (MemberName)");
            Sb.AppendLine("        {");
            foreach (var Slot in WidgetSlots)
            {
                var TypeName = FullTypeName(Slot.MemberType);
                Sb.Append("            case ").Append(SymbolQuote(Slot.MemberName)).AppendLine(":");
                Sb.Append("                this.@").Append(Slot.MemberName).Append(" = (Widget as ").Append(TypeName).Append(")");
                if (!Slot.IsNullable)
                {
                    Sb.Append('!');
                }
                Sb.AppendLine(";");
                Sb.AppendLine("                return true;");
            }
            Sb.AppendLine("            default:");
            Sb.AppendLine("                return false;");
            Sb.AppendLine("        }");
            Sb.AppendLine("    }");
            Sb.AppendLine();

            Sb.AppendLine("    bool global::SharpEngine.UI.IUiGeneratedController.TryAssignControllerSlot(string MemberName, global::SharpEngine.UI.UiControllerBase? Controller)");
            Sb.AppendLine("    {");
            Sb.AppendLine("        switch (MemberName)");
            Sb.AppendLine("        {");
            foreach (var Slot in ControllerSlots)
            {
                var TypeName = FullTypeName(Slot.MemberType);
                Sb.Append("            case ").Append(SymbolQuote(Slot.MemberName)).AppendLine(":");
                Sb.Append("                this.@").Append(Slot.MemberName).Append(" = (Controller as ").Append(TypeName).Append(")");
                if (!Slot.IsNullable)
                {
                    Sb.Append('!');
                }
                Sb.AppendLine(";");
                Sb.AppendLine("                return true;");
            }
            Sb.AppendLine("            default:");
            Sb.AppendLine("                return false;");
            Sb.AppendLine("        }");
            Sb.AppendLine("    }");
            Sb.AppendLine();

            Sb.AppendLine("    bool global::SharpEngine.UI.IUiGeneratedController.TryAssignAnimationSlot(string MemberName, global::SharpEngine.UI.UiAnimationHandle? Animation)");
            Sb.AppendLine("    {");
            Sb.AppendLine("        switch (MemberName)");
            Sb.AppendLine("        {");
            foreach (var Slot in AnimationSlots)
            {
                Sb.Append("            case ").Append(SymbolQuote(Slot.MemberName)).AppendLine(":");
                Sb.Append("                this.@").Append(Slot.MemberName).Append(" = Animation");
                if (!Slot.IsNullable)
                {
                    Sb.Append('!');
                }
                Sb.AppendLine(";");
                Sb.AppendLine("                return true;");
            }
            Sb.AppendLine("            default:");
            Sb.AppendLine("                return false;");
            Sb.AppendLine("        }");
            Sb.AppendLine("    }");
            Sb.AppendLine();
        }

        var IfacePrefix = IsController
            ? "global::SharpEngine.UI.IUiGeneratedController"
            : "global::SharpEngine.UI.IUiGeneratedBehavior";

        Sb.Append("    bool ").Append(IfacePrefix).AppendLine(".TryGetUiProperty(string PropertyName, out object? Value)");
        Sb.AppendLine("    {");
        foreach (var Prop in Properties)
        {
            if (!Prop.CanRead)
            {
                continue;
            }
            Sb.Append("        if (string.Equals(PropertyName, ").Append(SymbolQuote(Prop.BindingName))
              .Append(", global::System.StringComparison.OrdinalIgnoreCase) || string.Equals(PropertyName, ")
              .Append(SymbolQuote(Prop.PropertyName)).AppendLine(", global::System.StringComparison.OrdinalIgnoreCase))");
            Sb.AppendLine("        {");
            Sb.Append("            Value = this.@").Append(Prop.PropertyName).AppendLine(";");
            Sb.AppendLine("            return true;");
            Sb.AppendLine("        }");
        }
        Sb.AppendLine("        Value = null;");
        Sb.AppendLine("        return false;");
        Sb.AppendLine("    }");
        Sb.AppendLine();

        Sb.Append("    bool ").Append(IfacePrefix).AppendLine(".TrySetUiProperty(string PropertyName, object? Value)");
        Sb.AppendLine("    {");
        foreach (var Prop in Properties)
        {
            if (!Prop.CanWrite)
            {
                continue;
            }
            var TypeName = FullTypeNamePreserveNullable(Prop.PropertyType);
            Sb.Append("        if (string.Equals(PropertyName, ").Append(SymbolQuote(Prop.BindingName))
              .Append(", global::System.StringComparison.OrdinalIgnoreCase) || string.Equals(PropertyName, ")
              .Append(SymbolQuote(Prop.PropertyName)).AppendLine(", global::System.StringComparison.OrdinalIgnoreCase))");
            Sb.AppendLine("        {");
            Sb.Append("            ").Append(TypeName).AppendLine(" TypedValue;");
            Sb.Append("            if (global::SharpEngine.UI.UiValueConverter.TryConvert<").Append(TypeName).AppendLine(">(Value, out TypedValue))");
            Sb.AppendLine("            {");
            Sb.Append("                this.@").Append(Prop.PropertyName).AppendLine(" = TypedValue;");
            Sb.AppendLine("                return true;");
            Sb.AppendLine("            }");
            Sb.AppendLine("            return false;");
            Sb.AppendLine("        }");
        }
        Sb.AppendLine("        return false;");
        Sb.AppendLine("    }");
        Sb.AppendLine("}");
        Sb.AppendLine("#pragma warning restore CS8601");
        return Sb.ToString();
    }

    private static void EmitModuleInitializer(
        SourceProductionContext Context,
        Compilation Compilation,
        List<GeneratedRegistration> Registrations)
    {
        var SafeAsm = string.Concat((Compilation.AssemblyName ?? "Module").Select(C => char.IsLetterOrDigit(C) ? C : '_'));
        var Sb = new StringBuilder();
        Sb.AppendLine("// <auto-generated/>");
        Sb.AppendLine("#nullable enable");
        Sb.AppendLine("namespace SharpEngine.Generated;");
        Sb.Append("internal static class UiControllerBehaviorInit_").Append(SafeAsm).AppendLine();
        Sb.AppendLine("{");
        Sb.AppendLine("    [global::System.Runtime.CompilerServices.ModuleInitializer]");
        Sb.AppendLine("    internal static void Register()");
        Sb.AppendLine("    {");
        foreach (var Item in Registrations)
        {
            if (Item.IsController)
            {
                Sb.Append("        global::SharpEngine.UI.UiControllerRegistry.RegisterGeneratedFactory(typeof(")
                  .Append(Item.FullTypeName).Append("), () => new ").Append(Item.FullTypeName).AppendLine("());");
            }
            else
            {
                Sb.Append("        global::SharpEngine.UI.UiBehaviorRegistry.RegisterGeneratedFactory(typeof(")
                  .Append(Item.FullTypeName).Append("), () => new ").Append(Item.FullTypeName).AppendLine("());");
            }
        }
        Sb.AppendLine("    }");
        Sb.AppendLine("}");
        Context.AddSource("SharpUiControllerBehaviorCatalog.g.cs", Sb.ToString());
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

    private static bool DerivesFrom(ITypeSymbol Type, INamedTypeSymbol BaseType)
    {
        for (var Cursor = Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
             Cursor is not null;
             Cursor = Cursor.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(Cursor, BaseType))
            {
                return true;
            }
        }
        return false;
    }

    private static string ResolvePropertyBindingName(IPropertySymbol Prop, AttributeData PropAttr)
    {
        foreach (var Named in PropAttr.NamedArguments)
        {
            if (Named.Key == "Name" && Named.Value.Value is string CustomName && !string.IsNullOrWhiteSpace(CustomName))
            {
                return CustomName.Trim();
            }
        }
        if (string.IsNullOrEmpty(Prop.Name) || char.IsLower(Prop.Name[0]))
        {
            return Prop.Name;
        }
        return char.ToLowerInvariant(Prop.Name[0]) + Prop.Name[1..];
    }

    private static string FullTypeName(ITypeSymbol Type)
    {
        return Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("?", string.Empty);
    }

    private static string FullTypeNamePreserveNullable(ITypeSymbol Type)
    {
        return Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
    }

    private static string SymbolQuote(string Text)
    {
        return SymbolDisplay.FormatLiteral(Text, true);
    }
}
