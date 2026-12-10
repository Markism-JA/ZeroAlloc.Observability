namespace Observability.Runtime.Egress.Tests;

public sealed class EgressRouteMaskTests
{
    [Fact]
    public void SharedMemory_Constant_PointsToSlotZero()
    {
        Assert.Equal(1UL, EgressRouteMask.SharedMemory);
        Assert.Equal(EgressRouteMask.SharedMemory, EgressRouteMask.ForDriver(0));
    }

    [Theory]
    [InlineData(0, 1UL << 0)]
    [InlineData(1, 1UL << 1)]
    [InlineData(63, 1UL << 63)]
    public void ForDriver_ValidRange_ComputesExactBit(int slot, ulong expected)
    {
        Assert.Equal(expected, EgressRouteMask.ForDriver(slot));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(128)]
    public void ForDriver_OutOfRange_ReturnsNone_WithoutAliasing(int slot)
    {
        // Must return 0UL (None), NEVER wrap around to 1UL << (slot & 63)
        Assert.Equal(EgressRouteMask.None, EgressRouteMask.ForDriver(slot));
    }
}
