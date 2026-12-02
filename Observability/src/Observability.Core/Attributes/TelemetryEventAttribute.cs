namespace Observability.Core.Attributes;

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class TelemetryEventAttribute : Attribute
{
    /// <summary>
    /// Explicit numerical template identifier.
    /// If 0, the Source Generator automatically derives a deterministic 32-bit hash
    /// from the fully qualified method name.
    /// </summary>
    public uint TemplateId { get; set; }

    /// <summary>
    /// Explicit override identifier used to resolve cross-assembly hash collisions
    /// detected by the Schema Exporter without requiring method renames.
    /// </summary>
    public uint OverrideId { get; set; }

    /// <summary>
    /// Diagnostic severity filtering threshold. Defaults to <see cref="DiagnosticLevel.Info"/>.
    /// </summary>
    public DiagnosticLevel Level { get; set; } = DiagnosticLevel.Info;

    /// <summary>
    /// Structured format template string (e.g., "Peer {peerId} connected on port {port}").
    /// </summary>
    public string Format { get; set; }

    /// <summary>
    /// Auto-hashed constructor: TemplateId is automatically derived at compile time by the Source Generator.
    /// </summary>
    public TelemetryEventAttribute(string format)
    {
        Format = format;
        TemplateId = 0;
    }

    /// <summary>
    /// Auto-hashed constructor with explicit severity level.
    /// </summary>
    public TelemetryEventAttribute(DiagnosticLevel level, string format = "")
    {
        Level = level;
        Format = format;
        TemplateId = 0;
    }

    /// <summary>
    /// Explicit template ID constructor (for fixed wire contracts or legacy compatibility).
    /// </summary>
    public TelemetryEventAttribute(uint templateId, string format = "")
    {
        TemplateId = templateId;
        Format = format;
    }

    /// <summary>
    /// Explicit template ID constructor with severity level.
    /// </summary>
    public TelemetryEventAttribute(uint templateId, DiagnosticLevel level, string format = "")
    {
        TemplateId = templateId;
        Level = level;
        Format = format;
    }
}
