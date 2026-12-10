using System.Diagnostics.CodeAnalysis;
using Observability.Probe.Primitives.Events.Highway;

namespace Observability.Runtime.Probe.Hosting;

/// <summary>
/// Canonical registry for declaring and leasing named SPSC highway contexts within a <see cref="ProbeHost"/>.
/// Eliminates manual byte-indexed routing and guarantees single-producer leasing semantics.
/// </summary>
public sealed class ProbeHighwayRegistry
{
    private readonly Dictionary<string, ProbeHighwayDeclaration> _declarations = new(
        StringComparer.OrdinalIgnoreCase
    );
    private readonly Dictionary<string, HighwayProbeContext> _leasedByName = new(
        StringComparer.OrdinalIgnoreCase
    );
    private readonly Dictionary<byte, HighwayProbeContext> _leasedById = new();
    private readonly HashSet<byte> _assignedIds = new();
    private byte _nextAutoId;

    public IReadOnlyCollection<string> HighwayNames => _declarations.Keys;
    public IReadOnlyCollection<ProbeHighwayDeclaration> Declarations => _declarations.Values;
    public int Count => _declarations.Count;

    public ProbeHighwayRegistry DefineHighway(
        string name,
        byte? highwayId = null,
        string? description = null
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (_declarations.ContainsKey(name))
        {
            throw new InvalidOperationException(
                $"Probe Highway '{name}' has already been defined."
            );
        }

        if (highwayId.HasValue)
        {
            if (_assignedIds.Contains(highwayId.Value))
            {
                throw new InvalidOperationException(
                    $"Probe Highway ID '{highwayId.Value}' has already been assigned to another highway."
                );
            }
            _assignedIds.Add(highwayId.Value);
        }

        _declarations[name] = new ProbeHighwayDeclaration(name, highwayId, description);
        return this;
    }

    public void MaterializeAll(ProbeHost host)
    {
        ArgumentNullException.ThrowIfNull(host);

        if (_declarations.Count > host.Options.HighwayCount)
        {
            throw new InvalidOperationException(
                $"[Probe Configuration Error] Declared {_declarations.Count} highways, which exceeds "
                    + $"ProbeHostOptions.HighwayCount ({host.Options.HighwayCount}). "
                    + $"Increase ProbeHostOptions.HighwayCount during probe configuration."
            );
        }

        foreach (var (name, decl) in _declarations)
        {
            byte id;
            if (decl.HighwayId.HasValue)
            {
                id = decl.HighwayId.Value;
            }
            else
            {
                while (_assignedIds.Contains(_nextAutoId))
                {
                    _nextAutoId++;
                }
                id = _nextAutoId++;
                _assignedIds.Add(id);
            }

            HighwayProbeContext context = host.CreateHighwayContext(id);
            _leasedByName[name] = context;
            _leasedById[id] = context;
        }
    }

    public HighwayProbeContext GetHighway(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!_leasedByName.TryGetValue(name, out var context))
        {
            throw new KeyNotFoundException(
                $"Probe Highway '{name}' was not defined or materialized. Registered highways: [{string.Join(", ", _declarations.Keys)}]."
            );
        }
        return context;
    }

    public HighwayProbeContext GetHighway(byte highwayId)
    {
        if (!_leasedById.TryGetValue(highwayId, out var context))
        {
            throw new KeyNotFoundException(
                $"Probe Highway with ID '{highwayId}' was not defined or materialized."
            );
        }
        return context;
    }

    public bool TryGetHighway(string name, [NotNullWhen(true)] out HighwayProbeContext? context)
    {
        return _leasedByName.TryGetValue(name, out context);
    }

    public bool TryGetHighway(byte highwayId, [NotNullWhen(true)] out HighwayProbeContext? context)
    {
        return _leasedById.TryGetValue(highwayId, out context);
    }
}
