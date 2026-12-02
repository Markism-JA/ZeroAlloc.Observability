using System.Globalization;
using System.Runtime.CompilerServices;
using Observability.TelemetryManifest.Schema.Repository;

namespace Observability.Cli.Formatting;

public static unsafe class DefaultEventFormatter
{
    public static SchemaRepository? ActiveSchema { get; set; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Format(
        uint templateId,
        ulong arg0,
        ulong arg1,
        char* destination,
        int capacity
    )
    {
        if (destination == null || capacity <= 0)
            return 0;

        var span = new Span<char>(destination, capacity);

        if (ActiveSchema != null && ActiveSchema.TryGetEvent(templateId, out _))
        {
            string formatted = ActiveSchema.FormatEvent(templateId, arg0, arg1);
            if (formatted.TryCopyTo(span))
            {
                return formatted.Length;
            }
        }

        // Fallback: format raw registers without managed allocations
        if (
            !span.TryWrite(
                CultureInfo.InvariantCulture,
                $"[TID:{templateId} Arg0:0x{arg0:X16} Arg1:0x{arg1:X16}]",
                out int written
            )
        )
        {
            return 0;
        }

        return written;
    }
}
