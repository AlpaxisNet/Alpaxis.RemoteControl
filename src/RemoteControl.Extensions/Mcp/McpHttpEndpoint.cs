using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using RemoteControl.Core;

namespace RemoteControl.Extensions;

/// <summary>
/// The MCP bridge's loopback HTTP endpoint: clients that cannot open the per-user pipe (a sandboxed process) POST JSON-RPC to
/// <c>http://127.0.0.1:&lt;port&gt;/mcp</c> with the header <c>Authorization: Bearer &lt;token&gt;</c> and get one JSON response per request.
/// </summary>
internal sealed class McpHttpEndpoint : IDisposable
{
    private const int MaximumHeaderBytes = 64 * 1024;
    private const int MaximumBodyBytes = 64 * 1024 * 1024;
    private readonly Func<string, Task<string?>> _handle;
    private readonly byte[] _token;
    private readonly int _port;
    private readonly AppLog _log;
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;

    /// <summary>Creates the endpoint; call <see cref="Start"/> to listen.</summary>
    /// <param name="handle">Handles one JSON-RPC request and returns the response, or null for a notification.</param>
    /// <param name="port">The loopback port.</param>
    /// <param name="token">The bearer token every request must carry.</param>
    /// <param name="log">Where problems are logged.</param>
    public McpHttpEndpoint(Func<string, Task<string?>> handle, int port, string token, AppLog log)
    {
        _handle = handle;
        _port = port;
        _token = Encoding.UTF8.GetBytes(token);
        _log = log;
    }

    /// <summary>The loopback address the endpoint listens on.</summary>
    public string Address => "http://127.0.0.1:" + _port.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/mcp";

    /// <summary>Starts listening on the loopback interface only.</summary>
    public void Start()
    {
        _listener = new TcpListener(IPAddress.Loopback, _port);
        _listener.Start();
        _ = Task.Run(() => AcceptAsync(_listener, _stop.Token));
    }

    /// <summary>Stops listening.</summary>
    public void Dispose()
    {
        try { _stop.Cancel(); } catch (AggregateException) { }
        _listener?.Stop();
    }

    private async Task AcceptAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false); }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                if (cancellationToken.IsCancellationRequested) return;
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                continue;
            }
            _ = Task.Run(() => ServeAsync(client, cancellationToken), cancellationToken);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                while (!cancellationToken.IsCancellationRequested && await ServeRequestAsync(stream, cancellationToken).ConfigureAwait(false)) { }
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException or SocketException) { }
            catch (Exception exception) { _log.Error("An MCP HTTP request failed", exception); }
        }
    }

    private async Task<bool> ServeRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new List<byte>();
        var one = new byte[4096];
        int end = -1;
        while (end < 0)
        {
            int read = await stream.ReadAsync(one, cancellationToken).ConfigureAwait(false);
            if (read == 0) return false;
            buffer.AddRange(one.AsSpan(0, read).ToArray());
            end = IndexOfHeaderEnd(buffer);
            if (end < 0 && buffer.Count > MaximumHeaderBytes) { await RespondAsync(stream, 431, null, cancellationToken, close: true).ConfigureAwait(false); return false; }
        }
        string[] head = Encoding.ASCII.GetString(buffer.GetRange(0, end).ToArray()).Split("\r\n");
        string[] request = head[0].Split(' ');
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in head.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        if (!headers.TryGetValue("Host", out string? host) || host != "127.0.0.1:" + _port && host != "localhost:" + _port || headers.ContainsKey("Origin"))
        {
            await RespondAsync(stream, 403, null, cancellationToken, close: true).ConfigureAwait(false);
            return false;
        }
        byte[] offered = Encoding.UTF8.GetBytes(headers.GetValueOrDefault("Authorization") ?? "");
        byte[] expected = Encoding.UTF8.GetBytes("Bearer " + Encoding.UTF8.GetString(_token));
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(offered), SHA256.HashData(expected)))
        {
            await RespondAsync(stream, 401, null, cancellationToken, close: true).ConfigureAwait(false);
            return false;
        }
        if (request.Length < 2 || request[0] != "POST" || request[1] != "/mcp")
        {
            await RespondAsync(stream, 405, null, cancellationToken, close: true).ConfigureAwait(false);
            return false;
        }
        if (!headers.TryGetValue("Content-Length", out string? lengthText) || !int.TryParse(lengthText, out int length) || length < 0 || length > MaximumBodyBytes)
        {
            await RespondAsync(stream, 411, null, cancellationToken, close: true).ConfigureAwait(false);
            return false;
        }
        var body = new byte[length];
        int have = Math.Min(length, buffer.Count - end - 4);
        if (have > 0) buffer.CopyTo(end + 4, body, 0, have);
        while (have < length)
        {
            int read = await stream.ReadAsync(body.AsMemory(have, length - have), cancellationToken).ConfigureAwait(false);
            if (read == 0) return false;
            have += read;
        }
        string? response = await _handle(Encoding.UTF8.GetString(body)).ConfigureAwait(false);
        bool close = headers.GetValueOrDefault("Connection")?.Equals("close", StringComparison.OrdinalIgnoreCase) == true;
        await RespondAsync(stream, response is null ? 202 : 200, response, cancellationToken, close).ConfigureAwait(false);
        return !close;
    }

    private static int IndexOfHeaderEnd(List<byte> buffer)
    {
        for (int index = 0; index + 3 < buffer.Count; index++)
        {
            if (buffer[index] == 13 && buffer[index + 1] == 10 && buffer[index + 2] == 13 && buffer[index + 3] == 10) return index;
        }
        return -1;
    }

    /// <summary>Writes a response; <paramref name="close"/> says the connection ends after it, so that a client does not send its
    /// next request on a connection the endpoint has closed.</summary>
    private static async Task RespondAsync(NetworkStream stream, int status, string? body, CancellationToken cancellationToken, bool close = false)
    {
        byte[] payload = body is null ? [] : Encoding.UTF8.GetBytes(body);
        string reason = status switch { 200 => "OK", 202 => "Accepted", 401 => "Unauthorized", 403 => "Forbidden", 405 => "Method Not Allowed", 411 => "Length Required", _ => "Error" };
        string head = $"HTTP/1.1 {status} {reason}\r\nContent-Length: {payload.Length}\r\n" + (body is null ? "" : "Content-Type: application/json\r\n")
            + (close ? "Connection: close\r\n" : "") + "\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cancellationToken).ConfigureAwait(false);
        if (payload.Length > 0) await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
