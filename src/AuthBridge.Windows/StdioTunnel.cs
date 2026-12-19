using System.Diagnostics;
using AuthBridge.Common;

namespace AuthBridge.Host;

/// <summary>Routes concurrent control requests to this helper, without listening on a remote TCP port.</summary>
internal static class StdioTunnel
{
    public static async Task ConnectAsync(Process ssh, Guid id, Helper helper, Action ready, CancellationToken cancel)
    {
        using var channel = new StdioChannel(ssh.StandardOutput.BaseStream, ssh.StandardInput.BaseStream);
        await channel.WaitForReadyAsync(id, cancel).WaitAsync(Ssh.ShortCommandTimeout, cancel);
        ready();
        await RunAsync(channel, helper.HandleAsync, cancel);
    }

    public static async Task RunAsync(StdioChannel channel, Func<HttpRequest, Task<HttpResponse>> handle, CancellationToken cancel)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var inFlight = new List<Task>();
        try
        {
            while (await channel.ReadAsync(Json.Default.HttpRequest, lifetime.Token) is { } packet)
            {
                inFlight.RemoveAll(task => task.IsCompletedSuccessfully);
                if (inFlight.Count >= 64)
                    throw new InvalidDataException("Too many concurrent SSH requests.");
                inFlight.Add(RespondAsync(packet.Id, packet.Message));
            }
        }
        finally
        {
            await lifetime.CancelAsync();
            await Task.WhenAll(inFlight);
        }

        async Task RespondAsync(int id, HttpRequest request)
        {
            try
            {
                var response = await handle(request).WaitAsync(lifetime.Token);
                await channel.WriteAsync(id, response, Json.Default.HttpResponse, lifetime.Token);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                // SSH disconnected during a long poll. The relay will resume it on the next connection.
            }
            catch
            {
                await lifetime.CancelAsync();
                throw;
            }
        }
    }
}
