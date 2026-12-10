using System.Text;

namespace Observability.Drivers.Egress.ClickHouse;

public static class ClickHouseEgressQueries
{
    public const string AsyncInsertSettingsWait =
        "async_insert=1&wait_for_async_insert=1&async_insert_deduplicate=1";
    public const string AsyncInsertSettingsNoWait =
        "async_insert=1&wait_for_async_insert=0&async_insert_deduplicate=1";

    public const string InsertEvents =
        "INSERT INTO `telemetry_events` (`TimestampNs`, `TemplateId`, `NodeId`, `HighwayId`, `Level`, `Arg0`, `Arg1`) FORMAT RowBinary";

    public const string OptimizeEventsTable = "OPTIMIZE TABLE `telemetry_events` FINAL;";

    public static string BuildHttpIngestPath(
        string insertQuery,
        bool asyncInsert = true,
        string? deduplicationToken = null,
        bool waitForAsyncInsert = true
    )
    {
        var sb = new StringBuilder("/?query=");
        sb.Append(Uri.EscapeDataString(insertQuery));

        if (asyncInsert)
        {
            sb.Append("&")
                .Append(waitForAsyncInsert ? AsyncInsertSettingsWait : AsyncInsertSettingsNoWait);
        }

        if (!string.IsNullOrEmpty(deduplicationToken))
        {
            sb.Append("&insert_deduplication_token=")
                .Append(Uri.EscapeDataString(deduplicationToken));
        }

        return sb.ToString();
    }
}
