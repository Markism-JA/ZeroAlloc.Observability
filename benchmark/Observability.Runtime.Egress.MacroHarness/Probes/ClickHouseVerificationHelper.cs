using System.Text.Json;

namespace Observability.Runtime.Egress.MacroHarness.Probes;

public static class ClickHouseVerificationHelper
{
    public static async Task ResetTablesAsync(string httpUrl)
    {
        using var client = new HttpClient();

        try
        {
            await client.PostAsync(
                $"{httpUrl}/?query={Uri.EscapeDataString("SYSTEM FLUSH ASYNC INSERT QUEUE;")}",
                null
            );
        }
        catch { }

        string ddlEvents = """
            CREATE TABLE IF NOT EXISTS `telemetry_events` (
                `TimestampNs` Int64,
                `TemplateId` UInt32,
                `NodeId` UInt16,
                `HighwayId` UInt8,
                `Level` UInt8,
                `Arg0` UInt64,
                `Arg1` UInt64
            ) ENGINE = MergeTree()
            PARTITION BY toDate(fromUnixTimestamp64Nano(`TimestampNs`))
            ORDER BY (HighwayId, TemplateId, TimestampNs)
            SETTINGS index_granularity = 8192;
            """;

        await client.PostAsync($"{httpUrl}/?query={Uri.EscapeDataString(ddlEvents)}", null);
        await client.PostAsync(
            $"{httpUrl}/?query={Uri.EscapeDataString("TRUNCATE TABLE `telemetry_events`;")}",
            null
        );
    }

    public static async Task<ulong> QueryServerRowCountAsync(string httpUrl, string tableName)
    {
        using var client = new HttpClient();

        try
        {
            await client.PostAsync(
                $"{httpUrl}/?query={Uri.EscapeDataString("SYSTEM FLUSH ASYNC INSERT QUEUE;")}",
                null
            );
        }
        catch { }

        string sql = $"SELECT count() AS count FROM `{tableName}` FORMAT JSONEachRow";

        var response = await client.GetStringAsync($"{httpUrl}/?query={Uri.EscapeDataString(sql)}");
        using var doc = JsonDocument.Parse(response.Trim());

        var countElement = doc.RootElement.GetProperty("count");
        return countElement.ValueKind switch
        {
            JsonValueKind.Number => countElement.GetUInt64(),
            JsonValueKind.String => ulong.Parse(countElement.GetString()!),
            _ => throw new InvalidOperationException(
                $"Unexpected JSON token kind '{countElement.ValueKind}' for count property."
            ),
        };
    }
}
