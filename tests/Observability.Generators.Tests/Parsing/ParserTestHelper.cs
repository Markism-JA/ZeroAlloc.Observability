using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Observability.Generators.Models;
using Observability.Generators.Parsing;

namespace Observability.Generators.Tests.Parsing;

internal static class ParserTestHelper
{
    private static readonly ConstructorInfo _attributeSyntaxContextCtor =
        typeof(GeneratorAttributeSyntaxContext).GetConstructors(
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
        )[0];

    public static EventDefinitionModel ParseEvent(
        string source,
        string methodName = "TestEvent",
        IEnumerable<MetadataReference>? references = null
    )
    {
        var compilation = TestCompilationHelper.CreateCompilation(source, references);
        var tree = compilation.SyntaxTrees.First();
        var model = compilation.GetSemanticModel(tree);

        var methodSyntax =
            tree.GetRoot()
                .DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .FirstOrDefault(m => m.Identifier.ValueText == methodName)
            ?? throw new InvalidOperationException(
                $"Method declaration '{methodName}' was not found in syntax tree."
            );

        var methodSymbol = (IMethodSymbol)model.GetDeclaredSymbol(methodSyntax)!;
        var attributes = methodSymbol.GetAttributes();

        var ctx = (GeneratorAttributeSyntaxContext)
            _attributeSyntaxContextCtor.Invoke([methodSyntax, methodSymbol, model, attributes]);

        return EventParser.Parse(ctx, CancellationToken.None)
            ?? throw new InvalidOperationException(
                $"EventParser returned null for '{methodName}'."
            );
    }

    public static MetricDefinitionModel ParseMetric(
        string source,
        string structName = "TestMetric",
        IEnumerable<MetadataReference>? references = null
    )
    {
        var compilation = TestCompilationHelper.CreateCompilation(source, references);
        var tree = compilation.SyntaxTrees.First();
        var model = compilation.GetSemanticModel(tree);

        var structSyntax =
            tree.GetRoot()
                .DescendantNodes()
                .OfType<StructDeclarationSyntax>()
                .FirstOrDefault(s => s.Identifier.ValueText == structName)
            ?? throw new InvalidOperationException(
                $"Struct declaration '{structName}' was not found in syntax tree."
            );

        var structSymbol = (INamedTypeSymbol)model.GetDeclaredSymbol(structSyntax)!;
        var attributes = structSymbol.GetAttributes();

        var ctx = (GeneratorAttributeSyntaxContext)
            _attributeSyntaxContextCtor.Invoke([structSyntax, structSymbol, model, attributes]);

        return MetricParser.Parse(ctx, CancellationToken.None)
            ?? throw new InvalidOperationException(
                $"MetricParser returned null for '{structName}'."
            );
    }

    public static DriverDefinitionModel ParseDriver(
        string source,
        string className = "TestDriver",
        IEnumerable<MetadataReference>? references = null
    )
    {
        var compilation = TestCompilationHelper.CreateCompilation(source, references);
        var tree = compilation.SyntaxTrees.First();
        var model = compilation.GetSemanticModel(tree);

        var classSyntax =
            tree.GetRoot()
                .DescendantNodes()
                .OfType<ClassDeclarationSyntax>()
                .FirstOrDefault(c => c.Identifier.ValueText == className)
            ?? throw new InvalidOperationException(
                $"Class declaration '{className}' was not found in syntax tree."
            );

        var classSymbol = (INamedTypeSymbol)model.GetDeclaredSymbol(classSyntax)!;
        var attributes = classSymbol.GetAttributes();

        var ctx = (GeneratorAttributeSyntaxContext)
            _attributeSyntaxContextCtor.Invoke([classSyntax, classSymbol, model, attributes]);

        return DriverParser.Parse(ctx, CancellationToken.None)
            ?? throw new InvalidOperationException(
                $"DriverParser returned null for '{className}'."
            );
    }
}
