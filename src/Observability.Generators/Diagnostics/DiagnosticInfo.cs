using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Observability.Generators.Models;

namespace Observability.Generators.Diagnostics;

public readonly record struct DiagnosticInfo(
    DiagnosticDescriptor Descriptor,
    string? FilePath,
    TextSpan TextSpan,
    LinePositionSpan LineSpan,
    EquatableArray<string> Arguments
)
{
    public string Id => Descriptor.Id;

    public DiagnosticSeverity Severity => Descriptor.DefaultSeverity;

    public static DiagnosticInfo Create(
        DiagnosticDescriptor descriptor,
        Location location,
        params string[] args
    )
    {
        if (!location.IsInSource)
        {
            return new DiagnosticInfo(
                descriptor,
                null,
                default,
                default,
                new EquatableArray<string>(args)
            );
        }

        return new DiagnosticInfo(
            descriptor,
            location.SourceTree?.FilePath,
            location.SourceSpan,
            location.GetLineSpan().Span,
            new EquatableArray<string>(args)
        );
    }

    public static DiagnosticInfo Create(
        DiagnosticDescriptor descriptor,
        Location location,
        params object?[] args
    )
    {
        string[] stringArgs = [.. args.Select(a => a?.ToString() ?? string.Empty)];

        return Create(descriptor, location, stringArgs);
    }

    public Diagnostic ToDiagnostic()
    {
        var location =
            FilePath != null ? Location.Create(FilePath, TextSpan, LineSpan) : Location.None;

        return Diagnostic.Create(Descriptor, location, Arguments.ToArray());
    }
}
