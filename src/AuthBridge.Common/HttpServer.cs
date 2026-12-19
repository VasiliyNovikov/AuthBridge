using System.Net;
using System.Net.Sockets;

namespace AuthBridge.Common;

/// <summary>A minimal HTTP/1.1 server for loopback endpoints.</summary>
public sealed class HttpServer : IAsyncDisposable
{
    private readonly Socket _listener;
    private readonly Func<HttpRequest, Task<HttpResponse>> _handler;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _accepting;

    private HttpServer(Socket listener, Func<HttpRequest, Task<HttpResponse>> handler)
    {
        _listener = listener;
        _handler = handler;
        _accepting = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndPoint!).Port;

    /// <summary>Starts listening; throws <see cref="SocketException"/> when the endpoint is unavailable.</summary>
    public static HttpServer Start(IPEndPoint endpoint, Func<HttpRequest, Task<HttpResponse>> handler)
    {
        var listener = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            if (OperatingSystem.IsWindows())
                listener.ExclusiveAddressUse = true; // Windows would otherwise let another socket share the port.
            if (endpoint.AddressFamily == AddressFamily.InterNetworkV6)
                listener.DualMode = false;
            listener.Bind(endpoint);
            listener.Listen();
            return new HttpServer(listener, handler);
        }
        catch
        {
            listener.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _listener.Dispose();
        await _accepting;
        _stopping.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (true)
        {
            try
            {
                var socket = await _listener.AcceptAsync(_stopping.Token);
                _ = ServeAsync(new NetworkStream(socket, ownsSocket: true), _handler, _stopping.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException && _stopping.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException)
            {
                // A client gave up before the connection was accepted.
            }
        }
    }

    /// <summary>Serve one control request and close the connection, whether a network stream or a named pipe.</summary>
    public static async Task ServeAsync(Stream connection, Func<HttpRequest, Task<HttpResponse>> handler, CancellationToken stopping)
    {
        await using var stream = connection;
        try
        {
            using var reading = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            reading.CancelAfter(TimeSpan.FromSeconds(30));
            var request = await Http.ReadRequestAsync(stream, reading.Token);
            var response = await handler(request);
            await Http.WriteResponseAsync(stream, response, includeBody: request.Method != "HEAD", stopping);
        }
        catch (Exception e) when (e is IOException or SocketException or InvalidDataException or OperationCanceledException)
        {
            // The client disconnected or sent an unsupported request.
        }
        catch (Exception e)
        {
            Log.Error(e, "HTTP request failed");
        }
    }
}
