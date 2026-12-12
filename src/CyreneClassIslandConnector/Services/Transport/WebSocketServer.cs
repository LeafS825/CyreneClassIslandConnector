using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace CyreneClassIslandConnector.Services.Transport;

/// <summary>
/// 极简 WebSocket 服务端（raw TCP 实现）。
/// <para>
/// 不使用 <c>HttpListener</c>，因为 Windows 上它依赖 http.sys 的 URL 保留，普通用户无权限绑定端口。
/// 直接用 <see cref="TcpListener"/> 只监听回环地址，既不需要提权，也天然不向公网开放。
/// </para>
/// </summary>
public sealed class WebSocketServer : IAsyncDisposable
{
    private const string WebSocketMagic = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private const int MaxHeaderBytes = 16 * 1024;
    private const int MaxPayloadBytes = 4 * 1024 * 1024;

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<Guid, WebSocketSession> _sessions = new();
    private Task? _acceptTask;

    /// <summary>实际监听的端口。</summary>
    public int Port { get; }

    /// <summary>收到文本消息时触发（会话，文本）。</summary>
    public event Func<WebSocketSession, string, Task>? TextMessageReceived;

    /// <summary>会话建立时触发。</summary>
    public event Func<WebSocketSession, Task>? SessionOpened;

    /// <summary>会话关闭时触发。</summary>
    public event Action<WebSocketSession>? SessionClosed;

    /// <summary>诊断日志。</summary>
    public event Action<string>? Log;

    public WebSocketServer(int port)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, false);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    /// <summary>
    /// 按给定起始端口与最大增量尝试绑定，返回可用的服务实例。
    /// </summary>
    public static WebSocketServer BindWithFallback(int startPort, int range, out int effectivePort, out IReadOnlyList<int> failedPorts)
    {
        var failed = new List<int>();
        for (var offset = 0; offset <= range; offset++)
        {
            var candidate = startPort + offset;
            if (candidate > 65535)
            {
                break;
            }

            try
            {
                var server = new WebSocketServer(candidate);
                effectivePort = candidate;
                failedPorts = failed;
                return server;
            }
            catch (SocketException ex)
            {
                failed.Add(candidate);
                System.Diagnostics.Debug.WriteLine($"[CCIC] WS 端口 {candidate} 不可用：{ex.SocketErrorCode}");
            }
        }

        effectivePort = -1;
        failedPorts = failed;
        throw new IOException($"无法在 {startPort}-{startPort + range} 范围内绑定 WebSocket 端口。");
    }

    /// <summary>启动接受连接的循环。</summary>
    public void Start()
    {
        _acceptTask ??= Task.Run(AcceptLoopAsync);
    }

    /// <summary>向所有会话广播。</summary>
    public async Task BroadcastAsync(string text)
    {
        foreach (var session in _sessions.Values)
        {
            try
            {
                await session.SendTextAsync(text, _cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CCIC] 广播失败：{ex.Message}");
            }
        }
    }

    /// <summary>当前连接数。</summary>
    public int SessionCount => _sessions.Count;

    /// <summary>所有活动会话。</summary>
    public IReadOnlyCollection<WebSocketSession> Sessions => _sessions.Values.ToList();

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log?.Invoke($"接受连接失败：{ex.Message}");
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        WebSocketSession? session = null;
        try
        {
            client.NoDelay = true;
            var stream = client.GetStream();
            var request = await ReadHttpRequestAsync(stream, _cts.Token).ConfigureAwait(false);
            if (request == null || !request.Headers.TryGetValue("sec-websocket-key", out var key))
            {
                await WriteHttpErrorAsync(stream, "400 Bad Request", "Expected a WebSocket handshake.").ConfigureAwait(false);
                client.Dispose();
                return;
            }

            var accept = Convert.ToBase64String(
                SHA1.HashData(Encoding.ASCII.GetBytes(key.Trim() + WebSocketMagic)));

            var builder = new StringBuilder();
            builder.Append("HTTP/1.1 101 Switching Protocols\r\n");
            builder.Append("Upgrade: websocket\r\n");
            builder.Append("Connection: Upgrade\r\n");
            builder.Append($"Sec-WebSocket-Accept: {accept}\r\n");
            builder.Append("Sec-WebSocket-Version: 13\r\n");
            builder.Append("\r\n");
            var responseBytes = Encoding.ASCII.GetBytes(builder.ToString());
            await stream.WriteAsync(responseBytes, _cts.Token).ConfigureAwait(false);
            await stream.FlushAsync(_cts.Token).ConfigureAwait(false);

            session = new WebSocketSession(Guid.NewGuid(), client, stream, request.Path);
            _sessions[session.Id] = session;
            Log?.Invoke($"WebSocket 已连接：{session.Id:N} ({request.Path})");

            if (SessionOpened != null)
            {
                await SessionOpened(session).ConfigureAwait(false);
            }

            await ReceiveLoopAsync(session).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CCIC] WS 连接异常：{ex.Message}");
        }
        finally
        {
            if (session != null)
            {
                _sessions.TryRemove(session.Id, out _);
                await session.DisposeAsync().ConfigureAwait(false);
                SessionClosed?.Invoke(session);
                Log?.Invoke($"WebSocket 已断开：{session.Id:N}");
            }

            client.Dispose();
        }
    }

    private async Task ReceiveLoopAsync(WebSocketSession session)
    {
        var buffer = new byte[8192];
        var messageBuffer = new MemoryStream();
        int? fragmentedOpcode = null;

        while (!_cts.IsCancellationRequested && session.IsOpen)
        {
            var header = await session.ReadExactAsync(2, _cts.Token).ConfigureAwait(false);
            if (header == null)
            {
                break;
            }

            var fin = (header[0] & 0x80) != 0;
            var opcode = header[0] & 0x0F;
            var masked = (header[1] & 0x80) != 0;
            long length = header[1] & 0x7F;

            if (length == 126)
            {
                var ext = await session.ReadExactAsync(2, _cts.Token).ConfigureAwait(false);
                if (ext == null) break;
                length = (ext[0] << 8) | ext[1];
            }
            else if (length == 127)
            {
                var ext = await session.ReadExactAsync(8, _cts.Token).ConfigureAwait(false);
                if (ext == null) break;
                length = 0;
                for (var i = 0; i < 8; i++)
                {
                    length = (length << 8) | ext[i];
                }
            }

            if (length < 0 || length > MaxPayloadBytes)
            {
                await session.CloseAsync(WebSocketCloseStatus.MessageTooBig, "payload too large").ConfigureAwait(false);
                break;
            }

            byte[]? mask = null;
            if (masked)
            {
                mask = await session.ReadExactAsync(4, _cts.Token).ConfigureAwait(false);
                if (mask == null) break;
            }

            var payload = length == 0 ? [] : await session.ReadExactAsync((int)length, _cts.Token).ConfigureAwait(false);
            if (payload == null)
            {
                break;
            }

            if (mask != null)
            {
                for (var i = 0; i < payload.Length; i++)
                {
                    payload[i] ^= mask[i % 4];
                }
            }

            switch (opcode)
            {
                case 0x8: // close
                    await session.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye").ConfigureAwait(false);
                    return;

                case 0x9: // ping
                    await session.SendFrameAsync(0xA, payload, _cts.Token).ConfigureAwait(false);
                    continue;

                case 0xA: // pong
                    continue;

                case 0x0: // continuation
                    messageBuffer.Write(payload);
                    if (!fin)
                    {
                        continue;
                    }

                    var complete = Encoding.UTF8.GetString(messageBuffer.ToArray());
                    messageBuffer.SetLength(0);
                    var op = fragmentedOpcode ?? 0x1;
                    fragmentedOpcode = null;
                    if (op == 0x1 && TextMessageReceived != null)
                    {
                        await TextMessageReceived(session, complete).ConfigureAwait(false);
                    }

                    continue;

                case 0x1: // text
                case 0x2: // binary
                    if (!fin)
                    {
                        fragmentedOpcode = opcode;
                        messageBuffer.Write(payload);
                        continue;
                    }

                    if (opcode == 0x1 && TextMessageReceived != null)
                    {
                        var text = Encoding.UTF8.GetString(payload);
                        await TextMessageReceived(session, text).ConfigureAwait(false);
                    }

                    continue;

                default:
                    continue;
            }
        }
    }

    private static async Task<HttpHandshake?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[MaxHeaderBytes];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), token).ConfigureAwait(false);
            if (read <= 0)
            {
                return null;
            }

            total += read;
            var text = Encoding.ASCII.GetString(buffer, 0, total);
            var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end < 0)
            {
                continue;
            }

            var lines = text[..end].Split("\r\n");
            if (lines.Length == 0)
            {
                return null;
            }

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                var idx = line.IndexOf(':');
                if (idx <= 0)
                {
                    continue;
                }

                headers[line[..idx].Trim()] = line[(idx + 1)..].Trim();
            }

            var requestLine = lines[0].Split(' ');
            var path = requestLine.Length > 1 ? requestLine[1] : "/";
            return new HttpHandshake(path, headers);
        }

        return null;
    }

    private static async Task WriteHttpErrorAsync(NetworkStream stream, string status, string message)
    {
        var body = message;
        var response = $"HTTP/1.1 {status}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
        var bytes = Encoding.UTF8.GetBytes(response);
        await stream.WriteAsync(bytes).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            _listener.Stop();
        }
        catch
        {
            // ignore
        }

        foreach (var session in _sessions.Values)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }

        _sessions.Clear();

        if (_acceptTask != null)
        {
            try
            {
                await _acceptTask.ConfigureAwait(false);
            }
            catch
            {
                // ignore
            }
        }

        _cts.Dispose();
    }

    private sealed record HttpHandshake(string Path, Dictionary<string, string> Headers);
}

/// <summary>WebSocket 关闭状态码。</summary>
public enum WebSocketCloseStatus
{
    NormalClosure = 1000,
    GoingAway = 1001,
    ProtocolError = 1002,
    UnsupportedData = 1003,
    MessageTooBig = 1009
}

/// <summary>
/// 单个 WebSocket 会话，负责帧的收发。
/// </summary>
public sealed class WebSocketSession : IAsyncDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private int _closed;

    internal WebSocketSession(Guid id, TcpClient client, NetworkStream stream, string path)
    {
        Id = id;
        _client = client;
        _stream = stream;
        Path = path;
    }

    public Guid Id { get; }
    public string Path { get; }
    public string RemoteAddress => _client.Client.RemoteEndPoint?.ToString() ?? "";

    /// <summary>握手中携带的客户端标识（由上层在 hello 后填充）。</summary>
    public string ClientId { get; set; } = "unknown";

    /// <summary>会话是否仍然打开。</summary>
    public bool IsOpen => Volatile.Read(ref _closed) == 0 && _client.Connected;

    internal async Task<byte[]?> ReadExactAsync(int count, CancellationToken token)
    {
        var buffer = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var read = await _stream.ReadAsync(buffer.AsMemory(offset, count - offset), token).ConfigureAwait(false);
            if (read <= 0)
            {
                return null;
            }

            offset += read;
        }

        return buffer;
    }

    /// <summary>发送文本消息。</summary>
    public async Task SendTextAsync(string text, CancellationToken token = default)
    {
        if (!IsOpen)
        {
            return;
        }

        var payload = Encoding.UTF8.GetBytes(text);
        await SendFrameAsync(0x1, payload, token).ConfigureAwait(false);
    }

    internal async Task SendFrameAsync(byte opcode, byte[] payload, CancellationToken token = default)
    {
        if (Volatile.Read(ref _closed) != 0)
        {
            return;
        }

        var length = payload.Length;
        byte[] header;
        if (length <= 125)
        {
            header = [(byte)(0x80 | opcode), (byte)length];
        }
        else if (length <= 65535)
        {
            header = [(byte)(0x80 | opcode), 126, (byte)(length >> 8), (byte)(length & 0xFF)];
        }
        else
        {
            header = new byte[10];
            header[0] = (byte)(0x80 | opcode);
            header[1] = 127;
            for (var i = 0; i < 8; i++)
            {
                header[9 - i] = (byte)((length >> (8 * i)) & 0xFF);
            }
        }

        await _sendLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(header, token).ConfigureAwait(false);
            if (length > 0)
            {
                await _stream.WriteAsync(payload, token).ConfigureAwait(false);
            }

            await _stream.FlushAsync(token).ConfigureAwait(false);
        }
        catch
        {
            Interlocked.Exchange(ref _closed, 1);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>发送关闭帧并关闭连接。</summary>
    public async Task CloseAsync(WebSocketCloseStatus status, string reason)
    {
        var reasonBytes = Encoding.UTF8.GetBytes(reason);
        var payload = new byte[2 + reasonBytes.Length];
        payload[0] = (byte)((int)status >> 8);
        payload[1] = (byte)((int)status & 0xFF);
        reasonBytes.CopyTo(payload, 2);
        try
        {
            await SendFrameAsync(0x8, payload).ConfigureAwait(false);
        }
        catch
        {
            // ignore
        }

        await DisposeAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        try
        {
            _stream.Dispose();
        }
        catch
        {
            // ignore
        }

        _client.Dispose();
        await Task.CompletedTask.ConfigureAwait(false);
    }
}
