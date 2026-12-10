using System.Runtime.InteropServices;

namespace Observability.Reader.Discovery;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public readonly record struct NodeTransition(
    ushort NodeId,
    NodeTransitionType Transition,
    NodeLivenessState LivenessState
);
