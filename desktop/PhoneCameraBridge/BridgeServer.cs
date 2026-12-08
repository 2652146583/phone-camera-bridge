using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PhoneCameraBridge;

internal sealed class BridgeServer : IAsyncDisposable
{
    private readonly int _phonePort;
    private readonly int _obsPort;
    private const int MaxFrameBytes = 4 * 1024 * 1024;
    private readonly string _ip;
    private readonly string _token = PersistentSettings.GetOrCreateToken();
    private readonly ConcurrentDictionary<Guid, Channel<byte[]>> _viewers = new();
    private readonly SignalRelay _signals = new();
    private WebApplication? _app;
    private X509Certificate2? _certificate;
    private byte[]? _latestFrame;
    private long _lastFrameAt;
    private long _frameCount;
    private string? _senderAddress;

    public BridgeServer(string ip, int phonePort = 8443, int obsPort = 8765)
    {
        if (!IPAddress.TryParse(ip, out var parsed) || parsed.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            throw new ArgumentException("请选择有效的 IPv4 地址。", nameof(ip));
        if (phonePort is < 1 or > 65535 || obsPort is < 1 or > 65535 || phonePort == obsPort)
            throw new ArgumentOutOfRangeException(nameof(phonePort), "端口必须有效且不能相同。");
        _ip = ip;
        _phonePort = phonePort;
        _obsPort = obsPort;
    }

    public string PhoneUrl => $"https://{_ip}:{_phonePort}/send?token={_token}";
    public string ObsUrl => $"http://127.0.0.1:{_obsPort}/obs";
    public string DashboardUrl => $"http://127.0.0.1:{_obsPort}/";
    public string StatusUrl => $"http://127.0.0.1:{_obsPort}/status";
    public string SnapshotUrl => $"http://127.0.0.1:{_obsPort}/snapshot";

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_app is not null) throw new InvalidOperationException("服务已经启动。");
        var certificate = GetCertificate(_ip);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        if (Environment.GetEnvironmentVariable("PHONE_CAMERA_DEBUG") == "1")
        {
            builder.Logging.AddConsole();
            builder.Logging.SetMinimumLevel(LogLevel.Debug);
        }
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = MaxFrameBytes;
            options.Listen(IPAddress.Any, _phonePort, listen =>
            {
                listen.Protocols = HttpProtocols.Http1;
                listen.UseHttps(certificate);
            });
            options.Listen(IPAddress.Loopback, _obsPort);
        });
        var app = builder.Build();
        app.UseWebSockets();
        app.Run(HandleAsync);
        try
        {
            await app.StartAsync(cancellationToken);
            _app = app;
            _certificate = certificate;
        }
        catch
        {
            await app.DisposeAsync();
            certificate.Dispose();
            throw;
        }
    }

    public async Task StopAsync()
    {
        if (_app is null) return;
        var app = _app;
        _app = null;
        _signals.CloseAll();
        try
        {
            try { await app.StopAsync(TimeSpan.FromSeconds(2)); }
            catch (OperationCanceledException) { }
        }
        finally
        {
            await app.DisposeAsync();
            _certificate?.Dispose();
            _certificate = null;
            foreach (var viewer in _viewers.Values) viewer.Writer.TryComplete();
            _viewers.Clear();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private async Task HandleAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        var path = context.Request.Path.Value;
        if (context.Connection.LocalPort == _phonePort)
        {
            if (context.Request.Method == "GET" && path == "/send.js")
            {
                await JsAsync(context, "send.js");
                return;
            }
            if (!string.Equals(context.Request.Query["token"], _token, StringComparison.Ordinal))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (context.Request.Method == "GET" && path == "/send")
            {
                await HtmlAsync(context, "send.html");
                return;
            }
            if (context.Request.Method == "GET" && path == "/capabilities")
            {
                await context.Response.WriteAsJsonAsync(new { webrtc = true });
                return;
            }
            if (path == "/signal" && context.WebSockets.IsWebSocketRequest)
            {
                await _signals.AcceptAsync(context, true);
                return;
            }
            if (context.Request.Method == "POST" && path == "/frame")
            {
                await FrameAsync(context);
                return;
            }
        }
        else if (context.Connection.LocalPort == _obsPort)
        {
            if (path == "/signal" && context.WebSockets.IsWebSocketRequest)
            {
                await _signals.AcceptAsync(context, false);
                return;
            }
            if (context.Request.Method != "GET")
            {
                context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
                return;
            }
            switch (path)
            {
                case "/":
                    await HtmlAsync(context, "index.html", new Dictionary<string, string>
                    {
                        ["PHONE_URL"] = PhoneUrl,
                        ["OBS_URL"] = ObsUrl
                    });
                    return;
                case "/obs":
                    await HtmlAsync(context, "obs.html");
                    return;
                case "/obs.js":
                    await JsAsync(context, "obs.js");
                    return;
                case "/status":
                    await context.Response.WriteAsJsonAsync(new
                    {
                        active = IsActive || _signals.HasSender,
                        lastFrameAt = Interlocked.Read(ref _lastFrameAt),
                        frameCount = Interlocked.Read(ref _frameCount),
                        senderAddress = _senderAddress,
                        viewers = _viewers.Count + _signals.ViewerCount,
                        webrtcViewers = _signals.ViewerCount
                    });
                    return;
                case "/snapshot":
                    var frame = Volatile.Read(ref _latestFrame);
                    if (!IsActive || frame is null) { context.Response.StatusCode = 204; return; }
                    context.Response.ContentType = "image/jpeg";
                    await context.Response.Body.WriteAsync(frame, context.RequestAborted);
                    return;
                case "/stream":
                    await StreamAsync(context);
                    return;
            }
        }
        context.Response.StatusCode = StatusCodes.Status404NotFound;
    }

    private bool IsActive => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Interlocked.Read(ref _lastFrameAt) < 3000;

    private static async Task HtmlAsync(HttpContext context, string name, Dictionary<string, string>? values = null)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("public/" + name)
            ?? throw new FileNotFoundException("内置页面缺失：" + name);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var html = await reader.ReadToEndAsync(context.RequestAborted);
        if (values is not null)
            foreach (var pair in values) html = html.Replace("{{" + pair.Key + "}}", pair.Value, StringComparison.Ordinal);
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.WriteAsync(html, context.RequestAborted);
    }

    private static async Task JsAsync(HttpContext context, string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("public/" + name)
            ?? throw new FileNotFoundException("内置脚本缺失：" + name);
        context.Response.ContentType = "text/javascript; charset=utf-8";
        await stream.CopyToAsync(context.Response.Body, context.RequestAborted);
    }

    private async Task FrameAsync(HttpContext context)
    {
        if (context.Request.ContentLength > MaxFrameBytes)
        {
            context.Response.StatusCode = 413;
            return;
        }
        using var data = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted);
            if (read == 0) break;
            if (data.Length + read > MaxFrameBytes) { context.Response.StatusCode = 413; return; }
            await data.WriteAsync(buffer.AsMemory(0, read), context.RequestAborted);
        }
        var frame = data.ToArray();
        if (frame.Length < 4 || frame[0] != 0xff || frame[1] != 0xd8 || frame[^2] != 0xff || frame[^1] != 0xd9)
        {
            context.Response.StatusCode = 415;
            return;
        }
        Volatile.Write(ref _latestFrame, frame);
        Interlocked.Exchange(ref _lastFrameAt, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Interlocked.Increment(ref _frameCount);
        _senderAddress = context.Connection.RemoteIpAddress?.ToString();
        foreach (var viewer in _viewers.Values) viewer.Writer.TryWrite(frame);
        await context.Response.WriteAsJsonAsync(new { ok = true });
    }

    private async Task StreamAsync(HttpContext context)
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(2)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _viewers[id] = channel;
        var frame = Volatile.Read(ref _latestFrame);
        if (IsActive && frame is not null) channel.Writer.TryWrite(frame);
        context.Response.ContentType = "multipart/x-mixed-replace; boundary=camera-frame";
        try
        {
            await context.Response.StartAsync(context.RequestAborted);
            await foreach (var next in channel.Reader.ReadAllAsync(context.RequestAborted))
            {
                var header = Encoding.ASCII.GetBytes($"--camera-frame\r\nContent-Type: image/jpeg\r\nContent-Length: {next.Length}\r\n\r\n");
                await context.Response.Body.WriteAsync(header, context.RequestAborted);
                await context.Response.Body.WriteAsync(next, context.RequestAborted);
                await context.Response.Body.WriteAsync("\r\n"u8.ToArray(), context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
        finally { _viewers.TryRemove(id, out _); }
    }

    private sealed record CertificateMetadata(string Ip, string Password, DateTime CreatedUtc);

    private static X509Certificate2 GetCertificate(string ip)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhoneCameraBridge");
        Directory.CreateDirectory(folder);
        var pfxPath = Path.Combine(folder, "local-https.pfx");
        var infoPath = Path.Combine(folder, "local-https.json");
        if (File.Exists(pfxPath) && File.Exists(infoPath))
        {
            try
            {
                var info = JsonSerializer.Deserialize<CertificateMetadata>(File.ReadAllText(infoPath));
                if (info is not null && info.Ip == ip && info.CreatedUtc.AddMonths(11) > DateTime.UtcNow)
                    return X509CertificateLoader.LoadPkcs12FromFile(pfxPath, info.Password, X509KeyStorageFlags.UserKeySet);
            }
            catch (Exception) { /* Recreate an invalid or expired certificate. */ }
        }

        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Phone Camera Bridge", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Parse(ip));
        san.AddDnsName("localhost");
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1")], false));
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var pfx = created.Export(X509ContentType.Pkcs12, password);
        File.WriteAllBytes(pfxPath, pfx);
        File.WriteAllText(infoPath, JsonSerializer.Serialize(new CertificateMetadata(ip, password, DateTime.UtcNow)));
        return X509CertificateLoader.LoadPkcs12(pfx, password, X509KeyStorageFlags.UserKeySet);
    }
}
