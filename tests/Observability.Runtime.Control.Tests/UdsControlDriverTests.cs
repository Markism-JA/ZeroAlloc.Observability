using System.Net.Sockets;
using Observability.Core.Control;
using Observability.Runtime.Control.Driver;
using Observability.Runtime.Control.Router;
using Observability.Runtime.Control.Sink;
using Observability.Runtime.Control.Tests.Harness;
using Observability.Runtime.Control.Uds;

namespace Observability.Runtime.Control.Tests;

public class UdsControlDriverTests : IDisposable
{
    private const int FrameSize = 16;
    private readonly string _testSocketPath;
    private readonly ControlDriverRegistry _driverRegistry = new();
    private readonly FakeGateAdapter _gateAdapter = new();

    public UdsControlDriverTests()
    {
        _testSocketPath = Path.Combine(Path.GetTempPath(), $"ctrl_test_{Guid.NewGuid():N}.sock");
    }

    public void Dispose()
    {
        _gateAdapter.Dispose();
        _driverRegistry.Dispose();

        try
        {
            if (File.Exists(_testSocketPath))
                File.Delete(_testSocketPath);
        }
        catch { }
    }

    [Fact]
    public async Task UdsWireRoundTrip_ExecutesCleanly()
    {
        var udsOptions = new UdsControlDriverOptions
        {
            Enabled = true,
            SocketPath = _testSocketPath,
            MaxClients = 4,
        };

        using var bootstrapper = ControlBootstrapper.Boot(
            _driverRegistry,
            _gateAdapter.AcquireCommandSink(),
            out UnmanagedAckSink ackSink,
            ControlOptions.Default,
            udsOptions
        );

        // 1. Connect client socket to UDS endpoint
        using var client = new Socket(
            AddressFamily.Unix,
            SocketType.Stream,
            ProtocolType.Unspecified
        );
        await client.ConnectAsync(new UnixDomainSocketEndPoint(_testSocketPath));

        // 2. Transmit raw command wire frame
        var command = new DiagnosticGateCommandWireFrame
        {
            CorrelationId = 0xCAFEBABE,
            Opcode = DiagnosticGateWireOpcode.SetGlobalLevel,
            HighwayId = 0,
            Level = 4,
            Flags = 0x00,
            TargetNodeId = 1,
        };

        byte[] sendBuffer = SerializeCommand(in command);
        await client.SendAsync(sendBuffer, SocketFlags.None);

        // 3. Wait for gate adapter to receive the frame
        SpinWait.SpinUntil(() => _gateAdapter.ReceivedCommands.Count > 0, TimeSpan.FromSeconds(2));
        Assert.Single(_gateAdapter.ReceivedCommands);

        var received = _gateAdapter.ReceivedCommands.First();
        Assert.Equal(command.CorrelationId, received.Command.CorrelationId);
        Assert.Equal(command.Opcode, received.Command.Opcode);
        Assert.Equal(command.Level, received.Command.Level);
        Assert.Equal(command.TargetNodeId, received.Command.TargetNodeId);

        // 4. Emit ACK back through UDS
        var ack = new DiagnosticAckWireFrame
        {
            CorrelationId = received.Command.CorrelationId,
            StatusCode = DiagnosticStatusCode.Ok,
            OpCode = received.Command.Opcode,
            ActiveLevel = received.Command.Level,
            HasOverrides = 0,
            RespondingNodeId = received.Command.TargetNodeId,
        };

        ackSink.Ack(received.RouteToken, in ack);

        // 5. Client reads the exact 16-byte ACK frame from the socket
        byte[] recvBuffer = new byte[FrameSize];
        int totalRead = 0;
        while (totalRead < FrameSize)
        {
            int read = await client.ReceiveAsync(recvBuffer.AsMemory(totalRead), SocketFlags.None);
            if (read == 0)
                break;
            totalRead += read;
        }

        Assert.Equal(FrameSize, totalRead);

        DiagnosticAckWireFrame receivedAck = DeserializeAck(recvBuffer);
        Assert.Equal(ack.CorrelationId, receivedAck.CorrelationId);
        Assert.Equal(ack.StatusCode, receivedAck.StatusCode);
        Assert.Equal(ack.OpCode, receivedAck.OpCode);
        Assert.Equal(ack.ActiveLevel, receivedAck.ActiveLevel);
        Assert.Equal(ack.RespondingNodeId, receivedAck.RespondingNodeId);
    }

    [Fact]
    public async Task UdsReader_FragmentedFrames_ReassemblesCorrectly()
    {
        var udsOptions = new UdsControlDriverOptions
        {
            Enabled = true,
            SocketPath = _testSocketPath,
            MaxClients = 4,
        };

        using var bootstrapper = ControlBootstrapper.Boot(
            _driverRegistry,
            _gateAdapter.AcquireCommandSink(),
            ControlOptions.Default,
            udsOptions
        );

        using var client = new Socket(
            AddressFamily.Unix,
            SocketType.Stream,
            ProtocolType.Unspecified
        );
        await client.ConnectAsync(new UnixDomainSocketEndPoint(_testSocketPath));

        var command = new DiagnosticGateCommandWireFrame
        {
            CorrelationId = 0x12345678,
            Opcode = DiagnosticGateWireOpcode.ClearOverrides,
            HighwayId = 5,
            Level = 0,
            Flags = 0x02,
            TargetNodeId = 10,
        };

        byte[] frameBytes = SerializeCommand(in command);

        // Transmit frame split across multiple 4-byte chunks
        for (int i = 0; i < frameBytes.Length; i += 4)
        {
            await client.SendAsync(frameBytes.AsMemory(i, 4), SocketFlags.None);
            await Task.Delay(10);
        }

        SpinWait.SpinUntil(() => _gateAdapter.ReceivedCommands.Count > 0, TimeSpan.FromSeconds(2));

        Assert.Single(_gateAdapter.ReceivedCommands);
        var received = _gateAdapter.ReceivedCommands.First();
        Assert.Equal(command.CorrelationId, received.Command.CorrelationId);
        Assert.Equal(command.Opcode, received.Command.Opcode);
        Assert.Equal(command.HighwayId, received.Command.HighwayId);
        Assert.Equal(command.Flags, received.Command.Flags);
        Assert.Equal(command.TargetNodeId, received.Command.TargetNodeId);
    }

    [Fact]
    public void Bootstrapper_Dispose_CleansUpSocketFile()
    {
        var udsOptions = new UdsControlDriverOptions
        {
            Enabled = true,
            SocketPath = _testSocketPath,
        };

        var bootstrapper = ControlBootstrapper.Boot(
            _driverRegistry,
            _gateAdapter.AcquireCommandSink(),
            ControlOptions.Default,
            udsOptions
        );

        Assert.True(File.Exists(_testSocketPath));

        bootstrapper.Dispose();

        Assert.False(File.Exists(_testSocketPath));
    }

    #region Synchronous Native Conversion Helpers

    private static unsafe byte[] SerializeCommand(in DiagnosticGateCommandWireFrame command)
    {
        byte[] buffer = new byte[sizeof(DiagnosticGateCommandWireFrame)];
        fixed (byte* pBuf = buffer)
        {
            *(DiagnosticGateCommandWireFrame*)pBuf = command;
        }
        return buffer;
    }

    private static unsafe DiagnosticAckWireFrame DeserializeAck(byte[] buffer)
    {
        fixed (byte* pBuf = buffer)
        {
            return *(DiagnosticAckWireFrame*)pBuf;
        }
    }

    #endregion
}
