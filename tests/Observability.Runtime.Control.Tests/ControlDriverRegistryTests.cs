using Observability.Core.Control;
using Observability.Runtime.Control.Driver;
using Observability.Runtime.Control.Tests.Harness;

namespace Observability.Runtime.Control.Tests;

public unsafe class ControlDriverRegistryTests : IDisposable
{
    private readonly ControlDriverRegistry _registry = new();

    public void Dispose()
    {
        _registry.Dispose();
    }

    [Fact]
    public void SlotSlab_IsAlignedTo64Bytes()
    {
        SlotEntry* slots = _registry.DangerousGetSlotsPointer();
        nuint address = (nuint)slots;

        Assert.True(address % 64 == 0, $"Driver slot memory {address:X} must be 64-byte aligned.");
    }

    [Fact]
    public void RegisterDriver_AllocatesSequentialSlots_ThrowsWhenFull()
    {
        using var fake = new FakeDriverEndpoint();
        var vTable = fake.CreateVTable();

        for (byte i = 0; i < ControlDriverRegistry.MaxDrivers; i++)
        {
            byte assignedId = _registry.RegisterDriver(fake.Context, in vTable);
            Assert.Equal(i, assignedId);
        }

        // Slot 8 exceeds the 8-driver capacity
        Assert.Throws<InvalidOperationException>(() =>
            _registry.RegisterDriver(fake.Context, in vTable)
        );
    }

    [Fact]
    public void UnregisterDriver_RecyclesSlotForNextRegistration()
    {
        using var fake = new FakeDriverEndpoint();
        var vTable = fake.CreateVTable();

        byte id0 = _registry.RegisterDriver(fake.Context, in vTable);
        byte id1 = _registry.RegisterDriver(fake.Context, in vTable);

        _registry.Unregister(id0);

        byte recycledId = _registry.RegisterDriver(fake.Context, in vTable);
        Assert.Equal(id0, recycledId);
    }

    [Fact]
    public void EmitAck_TargetingInactiveSlot_DropsSilently()
    {
        var ack = new DiagnosticAckWireFrame();
        var route = ReturnRoute.Create(driverId: 5, clientToken: 42); // Unregistered slot

        // Should not throw or dereference invalid memory
        _registry.EmitAck(route, in ack);
    }
}
