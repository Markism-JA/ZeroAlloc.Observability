using System.Runtime.InteropServices;

namespace Observability.Runtime.Egress.MacroHarness.Native;

public static unsafe class LinuxAffinity
{
    private const string LibC = "libc";

    [DllImport(LibC, SetLastError = true)]
    private static extern int sched_setaffinity(int pid, nuint cpusetsize, ulong* mask);

    [DllImport(LibC, SetLastError = true)]
    private static extern int gettid();

    public static void PinCurrentThread(int cpuId)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            return;

        if (cpuId < 0 || cpuId >= 64)
            throw new ArgumentOutOfRangeException(nameof(cpuId), "Core ID must be 0-63.");

        ulong mask = 1UL << cpuId;
        int tid = gettid();
        int result = sched_setaffinity(tid, sizeof(ulong), &mask);

        if (result != 0)
        {
            int err = Marshal.GetLastPInvokeError();
            throw new InvalidOperationException(
                $"Failed to pin thread {tid} to CPU {cpuId}. Errno: {err}"
            );
        }
    }
}
