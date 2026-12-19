using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace AuthBridge.Common;

/// <summary>One reader and concurrent writers on a non-PTY SSH connection. A long poll must not block other callers.</summary>
public sealed class StdioChannel(Stream input, Stream output) : IDisposable
{
    public const string Command = "__tunnel";
    // Allow for the base64 expansion of a full callback inside a control message and then inside a frame.
    private const int MaxFrameBytes = 48 << 20;
    private readonly SemaphoreSlim _writer = new(1);

    public static string PipeName(Guid id) => $"bridge-{id:N}.pipe";

    private static byte[] Greeting(Guid id) => Encoding.ASCII.GetBytes($"authbridge/{Protocol.Version} {id:N}\n");

    public async Task AnnounceAsync(Guid id, CancellationToken cancel)
    {
        await output.WriteAsync(Greeting(id), cancel);
        await output.FlushAsync(cancel);
    }

    public async Task WaitForReadyAsync(Guid id, CancellationToken cancel)
    {
        var expected = Greeting(id);
        var received = new byte[expected.Length];
        await input.ReadExactlyAsync(received, cancel);
        if (!received.AsSpan().SequenceEqual(expected))
            throw new InvalidDataException("Unexpected Windows tunnel greeting. Check the client version and SSH startup output.");
    }

    public async Task WriteAsync<T>(int id, T message, JsonTypeInfo<T> type, CancellationToken cancel)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message, type);
        var header = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(header, id);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), body.Length);
        await _writer.WaitAsync(cancel);
        try
        {
            await output.WriteAsync(header, cancel);
            await output.WriteAsync(body, cancel);
            await output.FlushAsync(cancel);
        }
        finally
        {
            _writer.Release();
        }
    }

    public async Task<(int Id, T Message)?> ReadAsync<T>(JsonTypeInfo<T> type, CancellationToken cancel) where T : class
    {
        var header = new byte[8];
        var read = await input.ReadAsync(header, cancel);
        if (read == 0)
            return null;
        await input.ReadExactlyAsync(header.AsMemory(read), cancel);
        var id = BinaryPrimitives.ReadInt32LittleEndian(header);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (length is < 1 or > MaxFrameBytes)
            throw new InvalidDataException("Invalid SSH frame length.");
        var body = new byte[length];
        await input.ReadExactlyAsync(body, cancel);
        return (id, Decode(body, type));
    }

    private static T Decode<T>(byte[] body, JsonTypeInfo<T> type) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(body, type) ?? throw new InvalidDataException("Empty SSH message.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Malformed SSH message.", ex);
        }
    }

    public void Dispose() => _writer.Dispose();
}
