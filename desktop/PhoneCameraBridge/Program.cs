using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PhoneCameraBridge;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Contains("--headless"))
        {
            HeadlessAsync(args).GetAwaiter().GetResult();
            return;
        }
        using var singleInstance = new Mutex(true, "Local\\PhoneCameraBridge", out var firstInstance);
        if (!firstInstance)
        {
            MessageBox.Show("手机摄像头桥接已经在运行。", "手机摄像头桥接", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }

    private static async Task HeadlessAsync(string[] args)
    {
        var index = Array.IndexOf(args, "--ip");
        var ip = index >= 0 && index + 1 < args.Length ? args[index + 1] : AvailableIps().FirstOrDefault();
        if (ip is null) throw new InvalidOperationException("找不到可用的局域网 IPv4 地址。");
        var phonePort = ReadPort(args, "--phone-port", 8443);
        var obsPort = ReadPort(args, "--obs-port", 8765);
        await using var bridge = new BridgeServer(ip, phonePort, obsPort);
        await bridge.StartAsync();
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        try { await Task.Delay(Timeout.Infinite, cancellation.Token); }
        catch (OperationCanceledException) { }
    }

    private static int ReadPort(string[] args, string option, int fallback)
    {
        var index = Array.IndexOf(args, option);
        if (index < 0) return fallback;
        if (index + 1 >= args.Length || !int.TryParse(args[index + 1], out var port) || port is < 1 or > 65535)
            throw new ArgumentException($"{option} requires a TCP port between 1 and 65535.");
        return port;
    }

    public static IReadOnlyList<string> AvailableIps() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(network => network.OperationalStatus == OperationalStatus.Up)
        .SelectMany(network => network.GetIPProperties().UnicastAddresses)
        .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork)
        .Select(address => address.Address.ToString())
        .Where(ip => !ip.StartsWith("127.") && !ip.StartsWith("169.254."))
        .Distinct()
        .OrderByDescending(ip => ip.StartsWith("192.168.") || ip.StartsWith("10.") || Is172Private(ip))
        .ToList();

    private static bool Is172Private(string ip)
    {
        var parts = ip.Split('.');
        return parts.Length == 4 && parts[0] == "172" && int.TryParse(parts[1], out var second) && second is >= 16 and <= 31;
    }
}
