namespace Observability.Generators.Tests.Parsing;

public sealed class DriverParserTests
{
    [Fact]
    public void Parse_ValidDriverDeclaration_ExtractsSortedSlotsAndErrors()
    {
        const string source = """
            using Observability.Core.Egress.Attributes;

            namespace Engine.Egress;

            [EgressDriver(0x0001, "ClickHouseDriver", "Low-latency ClickHouse RowBinary daemon")]
            [DriverCustomSlot(1, "BatchesFlushed", "count", "Total partition flushes")]
            [DriverCustomSlot(0, "FramesQueued", "frames", "Total frames submitted")]
            [DriverError(0x0002, "SocketClosed", "Ingest transport disconnected")]
            [DriverError(0x0001, "BackpressureTimeout", "Partition queue full")]
            public class ClickHouseDriver { }
            """;

        var driver = ParserTestHelper.ParseDriver(source, "ClickHouseDriver");

        Assert.Empty(driver.Diagnostics);
        Assert.Equal(0x0001, driver.DriverTypeId);
        Assert.Equal("ClickHouseDriver", driver.Name);

        // Verify Slots are sorted ascending by SlotIndex for deterministic code-generation
        Assert.Equal(2, driver.Slots.Length);
        Assert.Equal(0, driver.Slots[0].SlotIndex);
        Assert.Equal("FramesQueued", driver.Slots[0].Name);
        Assert.Equal(1, driver.Slots[1].SlotIndex);
        Assert.Equal("BatchesFlushed", driver.Slots[1].Name);

        // Verify Errors are sorted ascending by Code
        Assert.Equal(2, driver.Errors.Length);
        Assert.Equal(0x0001, driver.Errors[0].Code);
        Assert.Equal("BackpressureTimeout", driver.Errors[0].Name);
        Assert.Equal(0x0002, driver.Errors[1].Code);
        Assert.Equal("SocketClosed", driver.Errors[1].Name);
    }

    [Fact]
    public void Parse_DuplicateCustomSlotIndex_EmitsOBS018()
    {
        const string source = """
            using Observability.Core.Egress.Attributes;

            namespace Engine.Egress;

            [EgressDriver(0x0001, "DuplicateSlotDriver")]
            [DriverCustomSlot(0, "FirstSlot")]
            [DriverCustomSlot(0, "DuplicateSlot")]
            public class DuplicateSlotDriver { }
            """;

        var driver = ParserTestHelper.ParseDriver(source, "DuplicateSlotDriver");

        Assert.Contains(driver.Diagnostics, d => d.Id == "OBS018");
    }

    [Fact]
    public void Parse_DuplicateDriverErrorCode_EmitsOBS0034()
    {
        const string source = """
            using Observability.Core.Egress.Attributes;

            namespace Engine.Egress;

            [EgressDriver(0x0001, "DuplicateErrorDriver")]
            [DriverError(0x0100, "ConnectionTimeout")]
            [DriverError(0x0100, "DuplicateTimeout")]
            public class DuplicateErrorDriver { }
            """;

        var driver = ParserTestHelper.ParseDriver(source, "DuplicateErrorDriver");

        Assert.Contains(driver.Diagnostics, d => d.Id == "OBS0034");
    }
}
