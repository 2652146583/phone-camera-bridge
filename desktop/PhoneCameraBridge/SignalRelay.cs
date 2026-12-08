using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace PhoneCameraBridge;

internal sealed class SignalRelay
{
    private readonly object _senderLock = new();
    private readonly ConcurrentDictionary<string, SignalPeer> _viewers = new();
    private SignalPeer? _sender;

    public bool HasSender { get { lock (_senderLock) return _sender is not null; } }
    public int ViewerCount => _viewers.Count;

    public async Task AcceptAsync(HttpContext context, bool sender)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        var socket = await context.WebSockets.AcceptWebSocketAsync();
        var peer = new SignalPeer(socket);
        if (sender) await RunSenderAsync(peer, context.RequestAborted);
        else await RunViewerAsync(peer, context.RequestAborted);
    }

    public void CloseAll()
    {
        SignalPeer? sender;
        lock (_senderLock) { sender = _sender; _sender = null; }
        sender?.Abort();
        foreach (var viewer in _viewers.Values) viewer.Abort();
        _viewers.Clear();
    }

    private async Task RunSenderAsync(SignalPeer peer, CancellationToken cancellationToken)
    {
        SignalPeer? old;
        lock (_senderLock) { old = _sender; _sender = peer; }
        old?.Abort();
        foreach (var viewer in _viewers.Values)
            await viewer.SendAsync("{\"type\":\"sender-ready\"}", cancellationToken);
        try
        {
            await peer.ReadAsync(async (message, json) =>
            {
                var type = json.TryGetProperty("type", out var typeValue) ? typeValue.GetString() : null;
                var id = json.TryGetProperty("viewerId", out var idValue) ? idValue.GetString() : null;
                if (type is ("answer" or "candidate" or "bye" or "mirror") && id is not null && _viewers.TryGetValue(id, out var viewer))
                    await viewer.SendAsync(message, cancellationToken);
            }, cancellationToken);
        }
        finally
        {
            var wasCurrent = false;
            lock (_senderLock) if (ReferenceEquals(_sender, peer)) { _sender = null; wasCurrent = true; }
            if (wasCurrent)
                foreach (var viewer in _viewers.Values)
                    await viewer.SendAsync("{\"type\":\"sender-gone\"}", CancellationToken.None);
            peer.Dispose();
        }
    }

    private async Task RunViewerAsync(SignalPeer peer, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("N");
        _viewers[id] = peer;
        await peer.SendAsync(JsonSerializer.Serialize(new { type = "welcome", viewerId = id, senderReady = HasSender }), cancellationToken);
        try
        {
            await peer.ReadAsync(async (message, json) =>
            {
                var type = json.TryGetProperty("type", out var typeValue) ? typeValue.GetString() : null;
                if (type is not ("offer" or "candidate" or "bye")) return;
                SignalPeer? sender;
                lock (_senderLock) sender = _sender;
                if (sender is null) return;
                using var doc = JsonDocument.Parse(message);
                var payload = new Dictionary<string, JsonElement>();
                foreach (var property in doc.RootElement.EnumerateObject()) payload[property.Name] = property.Value.Clone();
                payload["viewerId"] = JsonSerializer.SerializeToElement(id);
                var routed = JsonSerializer.Serialize(payload);
                await sender.SendAsync(routed, cancellationToken);
            }, cancellationToken);
        }
        finally
        {
            _viewers.TryRemove(id, out _);
            SignalPeer? sender;
            lock (_senderLock) sender = _sender;
            if (sender is not null)
                await sender.SendAsync(JsonSerializer.Serialize(new { type = "bye", viewerId = id }), CancellationToken.None);
            peer.Dispose();
        }
    }

    private sealed class SignalPeer(WebSocket socket) : IDisposable
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);

        public async Task SendAsync(string message, CancellationToken cancellationToken)
        {
            try
            {
                await _sendLock.WaitAsync(cancellationToken);
                try
                {
                    if (socket.State == WebSocketState.Open)
                        await socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, cancellationToken);
                }
                finally { _sendLock.Release(); }
            }
            catch (Exception error) when (error is WebSocketException or ObjectDisposedException or OperationCanceledException) { }
        }

        public async Task ReadAsync(Func<string, JsonElement, Task> onMessage, CancellationToken cancellationToken)
        {
            var buffer = new byte[16 * 1024];
            try
            {
                while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
                {
                    using var data = new MemoryStream();
                    ValueWebSocketReceiveResult result;
                    do
                    {
                        result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
                        if (result.MessageType == WebSocketMessageType.Close) return;
                        if (result.MessageType != WebSocketMessageType.Text || data.Length + result.Count > 256 * 1024) return;
                        await data.WriteAsync(buffer.AsMemory(0, result.Count), cancellationToken);
                    } while (!result.EndOfMessage);
                    try
                    {
                        var message = Encoding.UTF8.GetString(data.ToArray());
                        using var document = JsonDocument.Parse(message);
                        if (document.RootElement.ValueKind == JsonValueKind.Object)
                            await onMessage(message, document.RootElement);
                    }
                    catch (JsonException) { }
                }
            }
            catch (Exception error) when (error is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
        }

        public void Abort() => socket.Abort();
        public void Dispose() { socket.Dispose(); _sendLock.Dispose(); }
    }
}
