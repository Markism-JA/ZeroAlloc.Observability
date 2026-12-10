using System.Runtime.CompilerServices;
using Observability.Reader.Discovery;

namespace Observability.Reader.Client;

public sealed partial class ClusterReaderSession
{
    /// <summary>
    /// Executes a single discovery sweep across /dev/shm or the NT namespace.
    /// Emits topology mutations (node attach, stale, dead, detach) into <paramref name="transitions"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int PollTopology(Span<NodeTransition> transitions) => _tracker.PollTopology(transitions);

    /// <summary>
    /// Checks whether a specific node is currently mapped and active.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsNodeActive(ushort nodeId)
    {
        if (!_tracker.TryGetSlotIndex(nodeId, out int index))
            return false;

        ref readonly var slot = ref _tracker.GetSlotRef(index);
        return slot is { IsOccupied: true, Liveness: NodeLivenessState.Active };
    }

    /// <summary>
    /// Populates destination with all active logical node IDs discovered in the cluster.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetActiveNodeIds(Span<ushort> destination) => _tracker.GetActiveNodeIds(destination);

    /// <summary>
    /// Enumerates all active inbound highways configured on the target node.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetActiveHighways(ushort nodeId, Span<byte> destination) =>
        _tracker.GetActiveHighways(nodeId, destination);
}
