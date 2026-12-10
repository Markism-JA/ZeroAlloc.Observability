namespace Observability.Generators;

/// <summary>
/// Deterministic 32-bit FNV-1a compile-time string hasher.
/// Generates uniform 32-bit integers across the 4.29-billion address space.
/// </summary>
public static class TelemetryHasher
{
    private const uint FnvOffsetBasis = 2166136261U;
    private const uint FnvPrime = 16777619U;

    public static uint Hash32(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        uint hash = FnvOffsetBasis;
        for (int i = 0; i < text!.Length; i++)
        {
            char c = text[i];
            hash ^= (byte)c;
            hash *= FnvPrime;
            hash ^= (byte)(c >> 8);
            hash *= FnvPrime;
        }

        // Reserve 0 as the uninitialized/tombstone sentinel across all primitives
        return hash == 0 ? 1U : hash;
    }
}
