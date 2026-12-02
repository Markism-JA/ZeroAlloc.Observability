using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Memory.Allocators;
using Observability.Client.Events;

namespace Observability.Client.Sinks;

public sealed unsafe class NativeFileSink : IDisposable
{
    private const int _pageSize = 64 * 1024;

    private readonly FileStream _fileStream;
    private readonly byte* _slabA;
    private readonly byte* _slabB;

    private byte* _activeSlab;
    private int _activeBytes;

    private byte* _flushingSlab;
    private int _flushingBytes;

    private readonly object _syncLock = new();
    private Thread? _writerThread;

    private GCHandle _gcHandle;
    private uint _sinkId = uint.MaxValue;
    private ClientSinkRegistry? _boundRegistry;

    private int _isRunning;
    private int _isDisposed;

    public NativeFileSink(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentNullException(nameof(filePath));

        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _fileStream = new FileStream(
            filePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            1,
            FileOptions.WriteThrough
        );

        _slabA = (byte*)HeapAllocator.Allocate(_pageSize, 64);
        _slabB = (byte*)HeapAllocator.Allocate(_pageSize, 64);
        if (_slabA == null || _slabB == null)
            throw new OutOfMemoryException(
                "Failed to allocate native staging slabs for NativeFileSink."
            );

        _activeSlab = _slabA;
        _flushingSlab = _slabB;
        _activeBytes = 0;
        _flushingBytes = 0;
    }

    public void RegisterWith(ClientSinkRegistry registry)
    {
        if (Volatile.Read(ref _isDisposed) != 0)
            ThrowDisposed();

        var vtable = new ClientSinkVTable(
            pushFrame: &OnPushFrame,
            flush: &OnFlush,
            start: &OnStart,
            stop: &OnStop
        );

        _gcHandle = GCHandle.Alloc(this, GCHandleType.Normal);
        _boundRegistry = registry;
        _sinkId = registry.RegisterSink((void*)GCHandle.ToIntPtr(_gcHandle), in vtable);
    }

    #region Unmanaged C-ABI VTable Callbacks

    private static int OnStart(void* context) =>
        ((NativeFileSink)GCHandle.FromIntPtr((IntPtr)context).Target!).StartWorker();

    private static int OnPushFrame(
        void* context,
        ClientEventWireHeader* header,
        byte* utf8Payload,
        int payloadLength
    ) =>
        ((NativeFileSink)GCHandle.FromIntPtr((IntPtr)context).Target!).Append(
            header,
            utf8Payload,
            payloadLength
        );

    private static int OnFlush(void* context)
    {
        ((NativeFileSink)GCHandle.FromIntPtr((IntPtr)context).Target!).RequestFlush();
        return ClientSinkVTable.Success;
    }

    private static void OnStop(void* context) =>
        ((NativeFileSink)GCHandle.FromIntPtr((IntPtr)context).Target!).StopWorker();

    #endregion

    #region Internal Lifecycle & Worker Loop

    private int StartWorker()
    {
        lock (_syncLock)
        {
            if (Volatile.Read(ref _isRunning) == 1)
                return ClientSinkVTable.Success;

            Volatile.Write(ref _isRunning, 1);
            _writerThread = new Thread(WriterLoop)
            {
                Name = "obs-file-writer",
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal,
            };
            _writerThread.Start();
            return ClientSinkVTable.Success;
        }
    }

    private void StopWorker()
    {
        Thread? worker;

        lock (_syncLock)
        {
            if (Interlocked.Exchange(ref _isRunning, 0) == 0)
                return;

            worker = _writerThread;
            _writerThread = null;

            // Stage whatever uncommitted entries remain in the active slab
            if (_activeBytes > 0 && _flushingBytes == 0)
            {
                byte* temp = _activeSlab;
                _activeSlab = _flushingSlab;
                _flushingSlab = temp;

                _flushingBytes = _activeBytes;
                _activeBytes = 0;
            }

            Monitor.PulseAll(_syncLock);
        }

        if (worker != null && worker.IsAlive)
        {
            worker.Join(TimeSpan.FromSeconds(2));
        }

        lock (_syncLock)
        {
            FlushDirectRemaining();
        }
    }

    private void WriterLoop()
    {
        try
        {
            while (Volatile.Read(ref _isRunning) == 1)
            {
                int bytesToWrite;
                byte* slabToWrite;

                lock (_syncLock)
                {
                    while (_flushingBytes == 0 && Volatile.Read(ref _isRunning) == 1)
                    {
                        Monitor.Wait(_syncLock, 50);
                    }

                    bytesToWrite = _flushingBytes;
                    slabToWrite = _flushingSlab;
                }

                if (bytesToWrite > 0)
                {
                    try
                    {
                        _fileStream.Write(new ReadOnlySpan<byte>(slabToWrite, bytesToWrite));
                        _fileStream.Flush();
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"[NativeFileSink] Disk write error: {ex}");
                    }
                    finally
                    {
                        lock (_syncLock)
                        {
                            _flushingBytes = 0;
                            Monitor.PulseAll(_syncLock); // Always unblock waiting producers in SwapActiveSlabLocked
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[NativeFileSink] Writer fatal loop error: {ex}");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Append(ClientEventWireHeader* header, byte* payload, int length)
    {
        int maxPayload = _pageSize - 128;
        int safeLength = length > maxPayload ? maxPayload : length;
        int required = safeLength + 48;

        lock (_syncLock)
        {
            if (_activeBytes + required >= _pageSize)
            {
                SwapActiveSlabLocked();
            }

            Span<byte> dest = new Span<byte>(_activeSlab + _activeBytes, _pageSize - _activeBytes);
            int written = 0;

            dest[written++] = (byte)'[';
            System.Buffers.Text.Utf8Formatter.TryFormat(
                header->TimestampNs,
                dest.Slice(written),
                out int tsW
            );
            written += tsW;

            dest[written++] = (byte)']';
            dest[written++] = (byte)'[';
            dest[written++] = (byte)'L';
            System.Buffers.Text.Utf8Formatter.TryFormat(
                header->Level,
                dest.Slice(written),
                out int lvlW
            );
            written += lvlW;

            dest[written++] = (byte)']';
            dest[written++] = (byte)'[';
            dest[written++] = (byte)'C';
            System.Buffers.Text.Utf8Formatter.TryFormat(
                header->ChannelId,
                dest.Slice(written),
                out int chW
            );
            written += chW;

            dest[written++] = (byte)']';
            dest[written++] = (byte)' ';

            new ReadOnlySpan<byte>(payload, safeLength).CopyTo(dest.Slice(written));
            written += safeLength;
            dest[written++] = (byte)'\n';

            _activeBytes += written;
        }

        return ClientSinkVTable.Success;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RequestFlush()
    {
        lock (_syncLock)
        {
            if (_activeBytes > 0)
            {
                SwapActiveSlabLocked();
            }
        }
    }

    // Must be called with _syncLock held
    private void SwapActiveSlabLocked()
    {
        // Block until the background writer finishes committing the previous slab
        while (_flushingBytes > 0 && Volatile.Read(ref _isRunning) == 1)
        {
            Monitor.Wait(_syncLock);
        }

        if (_activeBytes == 0 || _flushingBytes > 0)
            return;

        byte* temp = _activeSlab;
        _activeSlab = _flushingSlab;
        _flushingSlab = temp;

        _flushingBytes = _activeBytes;
        _activeBytes = 0;

        Monitor.PulseAll(_syncLock); // Wake background writer thread
    }

    private void FlushDirectRemaining()
    {
        if (_flushingBytes > 0)
        {
            _fileStream.Write(new ReadOnlySpan<byte>(_flushingSlab, _flushingBytes));
            _flushingBytes = 0;
        }

        if (_activeBytes > 0)
        {
            _fileStream.Write(new ReadOnlySpan<byte>(_activeSlab, _activeBytes));
            _activeBytes = 0;
        }

        _fileStream.Flush();
    }

    #endregion

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
            return;

        if (_boundRegistry != null && _sinkId != uint.MaxValue)
        {
            _boundRegistry.UnregisterSink(_sinkId);
            _boundRegistry = null;
        }

        StopWorker();

        _fileStream.Dispose();

        if (_gcHandle.IsAllocated)
        {
            _gcHandle.Free();
        }

        if (_slabA != null)
            HeapAllocator.Free(_slabA);
        if (_slabB != null)
            HeapAllocator.Free(_slabB);
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed() =>
        throw new ObjectDisposedException(nameof(NativeFileSink));
}
