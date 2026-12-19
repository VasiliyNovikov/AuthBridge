using System.Collections.Concurrent;
using System.CommandLine;
using System.IO.Pipes;
using AuthBridge.Common;

namespace AuthBridge.Client;

/// <summary>Publishes a private pipe for the lifetime of one helper-initiated Windows SSH connection.</summary>
internal sealed class PipeBridge(StdioChannel channel, CancellationToken stopping)
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource<HttpResponse>> _pending = new();
    private int _nextId;

    public static Command Command()
    {
        var id = new Argument<Guid>("connection");
        var command = new Command(StdioChannel.Command) { Hidden = true, Arguments = { id } };
        command.SetAction(async (parse, cancel) =>
        {
            Log.Init(Bridge.StateDir, Log.ClientFile);
            using var channel = new StdioChannel(Console.OpenStandardInput(), Console.OpenStandardOutput());
            await RunAsync(Bridge.StateDir.FullName, parse.GetRequiredValue(id), channel, cancel);
            return 0;
        });
        return command;
    }

    internal static async Task RunAsync(string directory, Guid id, StdioChannel channel, CancellationToken cancel)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var bridge = new PipeBridge(channel, lifetime.Token);
        var name = StdioChannel.PipeName(id);
        using var first = Listen(name);
        using var marker = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write,
            FileShare.Read | FileShare.Delete, 1, FileOptions.DeleteOnClose);
        await channel.AnnounceAsync(id, lifetime.Token);
        var serving = bridge.AcceptAsync(name, first);
        var reading = bridge.ReadRepliesAsync();
        await Task.WhenAny(serving, reading);
        await lifetime.CancelAsync();
        try
        {
            await Task.WhenAll(serving, reading);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            // EOF on SSH cancels the outstanding pipe accept and any waiting requests.
        }
    }

    private static NamedPipeServerStream Listen(string name) =>
        new(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task AcceptAsync(string name, NamedPipeServerStream listener)
    {
        var clients = new List<Task>();
        try
        {
            while (true)
            {
                await listener.WaitForConnectionAsync(stopping);
                var connected = listener;
                listener = Listen(name);
                clients.RemoveAll(t => t.IsCompletedSuccessfully);
                clients.Add(HttpServer.ServeAsync(connected, ForwardAsync, stopping));
            }
        }
        finally
        {
            listener.Dispose();
            await Task.WhenAll(clients);
        }
    }

    private async Task<HttpResponse> ForwardAsync(HttpRequest request)
    {
        var id = Interlocked.Increment(ref _nextId);
        var reply = new TaskCompletionSource<HttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = reply;
        try
        {
            await channel.WriteAsync(id, request, Json.Default.HttpRequest, stopping);
            return await reply.Task.WaitAsync(stopping);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task ReadRepliesAsync()
    {
        while (await channel.ReadAsync(Json.Default.HttpResponse, stopping) is { } packet)
        {
            if (!_pending.TryGetValue(packet.Id, out var reply) || !reply.TrySetResult(packet.Message))
                throw new InvalidDataException("Unexpected SSH response ID.");
        }
    }
}
