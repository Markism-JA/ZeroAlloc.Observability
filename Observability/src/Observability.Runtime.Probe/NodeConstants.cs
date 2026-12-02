namespace Observability.Runtime.Probe
{
    public static class ProbeConstants
    {
        /// <summary>
        /// Default standalone / local-process node identifier.
        /// Used when the probe runs in isolation or without multi-node IPC coordination.
        /// </summary>
        public const ushort DefaultNodeId = 0;
        public const int DefaultMetricRegistryCapacity = 4096;
        public const long DefaultOutOfBandRingByteCapacity = 2 * 1024 * 1024; // 2MB
    }
}
