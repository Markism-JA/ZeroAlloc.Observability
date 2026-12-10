using System.Text.Json;
using System.Text.Json.Serialization;

namespace Observability.Cli.Configuration;

public sealed class DriverSlotDefinition
{
    [JsonPropertyName("slotIndex")]
    public int SlotIndex { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("unit")]
    public string Unit { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;
}

public sealed class DriverErrorDefinition
{
    [JsonPropertyName("code")]
    public int Code { get; set; }

    [JsonPropertyName("codeHex")]
    public string CodeHex { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;
}

public sealed class DriverDefinition
{
    [JsonPropertyName("driverTypeId")]
    public ushort DriverTypeId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("className")]
    public string ClassName { get; set; } = string.Empty;

    [JsonPropertyName("slots")]
    public List<DriverSlotDefinition> Slots { get; set; } = [];

    [JsonPropertyName("errors")]
    public List<DriverErrorDefinition> Errors { get; set; } = [];
}

public sealed class EgressManifestDocument
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0.0";

    [JsonPropertyName("drivers")]
    public List<DriverDefinition> Drivers { get; set; } = [];
}

public sealed class DriverManifestRepository
{
    private readonly Dictionary<ushort, DriverDefinition> _byTypeId = new();

    public static DriverManifestRepository Empty { get; } = new([]);

    public DriverManifestRepository(IEnumerable<DriverDefinition> drivers)
    {
        // Seed built-in SharedMemoryStoreDriver (0x0001) metadata so Slot 0 always decodes cleanly
        _byTypeId[0x0001] = new DriverDefinition
        {
            DriverTypeId = 0x0001,
            Name = "SharedMemory",
            ClassName = "SharedMemoryStoreDriver",
            Description = "In-memory circular event window (EVNT) and double-buffered latest metric slab (METR)",
            Slots =
            [
                new DriverSlotDefinition
                {
                    SlotIndex = 0,
                    Name = "ValidationFailures",
                    Unit = "batches",
                    Description = "Batches rejected due to null context, corrupted cursor, or invalid payload pointers"
                }
            ]
        };

        foreach (var d in drivers)
        {
            _byTypeId[d.DriverTypeId] = d;
        }
    }

    public static DriverManifestRepository Load(string path)
    {
        if (!File.Exists(path))
            return Empty;

        string json = File.ReadAllText(path);
        var doc = JsonSerializer.Deserialize<EgressManifestDocument>(
            json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }
        );

        return doc?.Drivers != null ? new DriverManifestRepository(doc.Drivers) : Empty;
    }

    public bool TryGetDriver(ushort typeId, out DriverDefinition? driver) =>
        _byTypeId.TryGetValue(typeId, out driver);

    public string GetDriverName(ushort typeId)
    {
        if (_byTypeId.TryGetValue(typeId, out var d) && !string.IsNullOrWhiteSpace(d.Name))
            return d.Name;

        return typeId switch
        {
            0x0001 => "SharedMemory",
            0x0002 => "ClickHouse",
            0x0003 => "Kafka",
            _ => $"Driver:0x{typeId:X4}",
        };
    }

    public IReadOnlyCollection<DriverDefinition> GetAllDrivers() => _byTypeId.Values;
}
