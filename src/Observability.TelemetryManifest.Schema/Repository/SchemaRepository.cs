using System.Text.Json;
using Observability.TelemetryManifest.Schema.Decoding;
using Observability.TelemetryManifest.Schema.Formatting;
using Observability.TelemetryManifest.Schema.Models;

namespace Observability.TelemetryManifest.Schema.Repository;

public sealed class SchemaRepository
{
    private static readonly JsonSerializerOptions DefaultJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly Dictionary<uint, EventDefinition> _eventsByTemplateId = new();
    private readonly Dictionary<string, EventDefinition> _eventsByName = new(
        StringComparer.OrdinalIgnoreCase
    );
    private readonly Dictionary<uint, MetricDefinition> _metricsById = new();
    private readonly Dictionary<string, MetricDefinition> _metricsByName = new(
        StringComparer.OrdinalIgnoreCase
    );

    public int EventsCount => _eventsByTemplateId.Count;
    public int MetricsCount => _metricsById.Count;

    public IReadOnlyCollection<EventDefinition> Events => _eventsByTemplateId.Values;
    public IReadOnlyCollection<MetricDefinition> Metrics => _metricsById.Values;

    public IReadOnlyCollection<EventDefinition> GetAllEvents() => _eventsByTemplateId.Values;

    public IReadOnlyCollection<MetricDefinition> GetAllMetrics() => _metricsById.Values;

    #region Serialization & Factories

    /// <summary>
    /// Loads and parses a telemetry schema manifest from a file path on disk.
    /// </summary>
    public static SchemaRepository Load(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException(
                $"Telemetry schema file not found at '{filePath}'.",
                filePath
            );

        string json = File.ReadAllText(filePath);
        return Parse(json);
    }

    /// <summary>
    /// Parses a telemetry schema manifest from a JSON string.
    /// </summary>
    public static SchemaRepository Parse(string json)
    {
        var manifest =
            JsonSerializer.Deserialize<SchemaManifest>(json, DefaultJsonOptions)
            ?? throw new InvalidOperationException(
                "Failed to deserialize telemetry schema manifest."
            );

        return CreateFromManifest(manifest);
    }

    /// <summary>
    /// Parses a telemetry schema manifest from a UTF-8 JSON byte span.
    /// </summary>
    public static SchemaRepository Parse(ReadOnlySpan<byte> utf8Json)
    {
        var manifest =
            JsonSerializer.Deserialize<SchemaManifest>(utf8Json, DefaultJsonOptions)
            ?? throw new InvalidOperationException(
                "Failed to deserialize telemetry schema manifest."
            );

        return CreateFromManifest(manifest);
    }

    private static SchemaRepository CreateFromManifest(SchemaManifest manifest)
    {
        var repo = new SchemaRepository();

        if (manifest.Events != null)
        {
            foreach (var evt in manifest.Events)
            {
                repo._eventsByTemplateId[evt.TemplateId] = evt;

                if (!string.IsNullOrEmpty(evt.MethodName))
                {
                    repo._eventsByName[evt.MethodName!] = evt;

                    if (!string.IsNullOrEmpty(evt.GroupName))
                    {
                        repo._eventsByName[$"{evt.GroupName}.{evt.MethodName}"] = evt;
                    }
                }
            }
        }

        if (manifest.Metrics != null)
        {
            foreach (var metric in manifest.Metrics)
            {
                repo._metricsById[metric.MetricTypeId] = metric;

                if (!string.IsNullOrEmpty(metric.StructName))
                {
                    repo._metricsByName[metric.StructName!] = metric;
                }

                if (!string.IsNullOrEmpty(metric.TableName))
                {
                    repo._metricsByName[metric.TableName!] = metric;
                }
            }
        }

        return repo;
    }

    #endregion

    #region Lookups

    public bool TryGetEvent(uint templateId, out EventDefinition? evt) =>
        _eventsByTemplateId.TryGetValue(templateId, out evt);

    public bool TryGetEventByName(string name, out EventDefinition? evt) =>
        _eventsByName.TryGetValue(name, out evt);

    public bool TryGetMetric(uint metricTypeId, out MetricDefinition? metric) =>
        _metricsById.TryGetValue(metricTypeId, out metric);

    public bool TryGetMetricByName(string name, out MetricDefinition? metric) =>
        _metricsByName.TryGetValue(name, out metric);

    #endregion

    #region Decoding & Formatting

    /// <summary>
    /// Formats an event into its interpolated string, handling all custom semantic specifiers.
    /// Falls back to raw hex registers if the template ID is unregistered.
    /// </summary>
    public string FormatEvent(uint templateId, ulong arg0, ulong arg1)
    {
        if (!_eventsByTemplateId.TryGetValue(templateId, out var evt))
        {
            return $"[TID:{templateId} Arg0:0x{arg0:X16} Arg1:0x{arg1:X16}]";
        }

        return EventMessageFormatter.Format(evt, arg0, arg1);
    }

    /// <summary>
    /// Unpacks all bitfield parameters of an event into strongly-typed object representations.
    /// </summary>
    public bool TryUnpackEventFields(
        uint templateId,
        ulong arg0,
        ulong arg1,
        out Dictionary<string, object> fields
    )
    {
        fields = new Dictionary<string, object>();

        if (!_eventsByTemplateId.TryGetValue(templateId, out var evt))
            return false;

        if (evt.Parameters == null || evt.Parameters.Count == 0)
            return true;

        foreach (var param in evt.Parameters)
        {
            ulong reg = param.ArgIndex == 0 ? arg0 : arg1;
            fields[param.Name] = BitFieldExtractor.Unpack(reg, param);
        }

        return true;
    }

    /// <summary>
    /// Unpacks all declared fields from an unmanaged binary metric payload.
    /// </summary>
    public bool TryUnpackMetricFields(
        uint metricTypeId,
        ReadOnlySpan<byte> payload,
        out Dictionary<string, object> fields
    )
    {
        fields = new Dictionary<string, object>();

        if (!_metricsById.TryGetValue(metricTypeId, out var metric))
            return false;

        if (metric.Fields == null || metric.Fields.Count == 0)
            return true;

        foreach (var field in metric.Fields)
        {
            var value = MetricPayloadDecoder.DecodeField(payload, field);
            if (value != null)
            {
                fields[field.Name] = value;
            }
        }

        return true;
    }

    #endregion
}
