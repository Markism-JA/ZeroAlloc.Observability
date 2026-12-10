using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Observability.Core.Control;

namespace Observability.Runtime.Control.Uds;

/// <summary>
/// Immutable specification configuring the Unix Domain Socket (UDS) local control-plane transport.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct UdsControlDriverOptions()
{
    public const string DefaultAppScope = "obs";
    public const byte DefaultUdsDriverId = 0;
    public const int DefaultMaxClients = 16;
    public const int DefaultListenBacklog = 16;

    public bool Enabled { get; init; } = true;
    public string? SocketPath { get; init; } = null;
    public string AppScope { get; init; } = UdsEndpointResolver.DefaultAppScope;
    public int MaxClients { get; init; } = DefaultMaxClients;
    public int ListenBacklog { get; init; } = DefaultListenBacklog;

    public static readonly UdsControlDriverOptions Default = new();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Validate()
    {
        if (Enabled && MaxClients is <= 0 or > 4095)
        {
            ThrowOutOfRange(
                nameof(MaxClients),
                "MaxClients must be between 1 and 4095 (bounded by 12-bit client token space)."
            );
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowOutOfRange(string name, string message) =>
        throw new ArgumentOutOfRangeException(name, message);
}
