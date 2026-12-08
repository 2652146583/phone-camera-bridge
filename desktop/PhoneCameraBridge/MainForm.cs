using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace PhoneCameraBridge;

internal sealed class MainForm : Form
{
    private readonly ComboBox _ip = new();
    private readonly Button _start = new();
    private readonly Button _stop = new();
    private readonly Button _openDashboard = new();
    private readonly Button _copyPhone = new();
    private readonly Button _copyObs = new();
    private readonly TextBox _phoneUrl = new();
    private readonly TextBox _obsUrl = new();
    private readonly Label _status = new();
    private readonly PictureBox _preview = new();
    private readonly WebView2 _livePreview = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 700 };
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2) };
    private BridgeServer? _bridge;
    private bool _busy;
    private bool _polling;
    private bool _closeInProgress;
    private bool _closeReady;
    private Task _startTask = Task.CompletedTask;
    private Task _stopTask = Task.CompletedTask;

    private static readonly Color Background = Color.FromArgb(13, 20, 32);
    private static readonly Color PanelColor = Color.FromArgb(24, 36, 53);
    private static readonly Color TextColor = Color.FromArgb(238, 245, 251);
    private static readonly Color MutedColor = Color.FromArgb(158, 181, 202);
    private static readonly Color Accent = Color.FromArgb(72, 189, 215);

    public MainForm()
    {
        Text = "手机摄像头桥接 · WebRTC 实时传输";
        ClientSize = new Size(900, 690);
        MinimumSize = new Size(760, 600);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Background;
        ForeColor = TextColor;
        Font = new Font("Microsoft YaHei UI", 10);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            Padding = new Padding(22),
            BackColor = Background
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 115));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 115));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 53));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        header.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        header.Controls.Add(new Label { Text = "手机摄像头桥接", Font = new Font(Font.FontFamily, 19, FontStyle.Bold), ForeColor = TextColor, Dock = DockStyle.Fill }, 0, 0);
        header.Controls.Add(new Label { Text = "Android 摄像头通过局域网实时送到 OBS", ForeColor = MutedColor, Dock = DockStyle.Fill }, 0, 1);
        root.Controls.Add(header, 0, 0);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, FlowDirection = FlowDirection.LeftToRight };
        actions.Controls.Add(new Label { Text = "电脑地址", ForeColor = MutedColor, AutoSize = true, Padding = new Padding(0, 12, 4, 0) });
        _ip.Width = 170;
        _ip.DropDownStyle = ComboBoxStyle.DropDownList;
        _ip.BackColor = PanelColor;
        _ip.ForeColor = TextColor;
        _ip.FlatStyle = FlatStyle.Flat;
        foreach (var ip in Program.AvailableIps()) _ip.Items.Add(ip);
        if (_ip.Items.Count > 0)
        {
            var preferred = PersistentSettings.ReadPreferredIp();
            var preferredIndex = preferred is null ? -1 : _ip.Items.IndexOf(preferred);
            _ip.SelectedIndex = preferredIndex >= 0 ? preferredIndex : 0;
        }
        actions.Controls.Add(_ip);
        StyleButton(_start, "启动服务", true, 105);
        StyleButton(_stop, "停止服务", false, 105);
        StyleButton(_openDashboard, "打开网页控制台", false, 150);
        _stop.Enabled = false;
        _openDashboard.Enabled = false;
        actions.Controls.Add(_start);
        actions.Controls.Add(_stop);
        actions.Controls.Add(_openDashboard);
        root.Controls.Add(actions, 0, 1);

        root.Controls.Add(LinkPanel("手机连接地址", "手机打开此地址后加入书签，以后直接从书签连接，无需重新复制。", _phoneUrl, _copyPhone, "复制手机地址"), 0, 2);
        root.Controls.Add(LinkPanel("OBS 浏览器来源", "在 OBS 添加“浏览器”来源，宽 1280、高 720。系统摄像头设备需通过 OBS 虚拟摄像头输出。", _obsUrl, _copyObs, "复制 OBS 地址"), 0, 3);

        _status.Text = _ip.Items.Count == 0 ? "未找到局域网地址，请先连接网络。" : "正在准备启动…";
        _status.ForeColor = MutedColor;
        _status.Dock = DockStyle.Fill;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        root.Controls.Add(_status, 0, 4);

        var previewPanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black, Padding = new Padding(1) };
        _preview.Dock = DockStyle.Fill;
        _preview.SizeMode = PictureBoxSizeMode.Zoom;
        _preview.BackColor = Color.Black;
        previewPanel.Controls.Add(_preview);
        _livePreview.Dock = DockStyle.Fill;
        _livePreview.Visible = false;
        previewPanel.Controls.Add(_livePreview);
        root.Controls.Add(previewPanel, 0, 5);

        _start.Click += (_, _) => _startTask = StartBridgeAsync();
        _stop.Click += (_, _) => _stopTask = StopBridgeAsync();
        _openDashboard.Click += (_, _) => OpenDashboard();
        _copyPhone.Click += (_, _) => Copy(_phoneUrl);
        _copyObs.Click += (_, _) => Copy(_obsUrl);
        _timer.Tick += async (_, _) => await PollAsync();
        Shown += (_, _) => { if (_ip.Items.Count > 0) _startTask = StartBridgeAsync(); };
    }

    private static Panel LinkPanel(string title, string description, TextBox box, Button copy, string buttonText)
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = PanelColor, Padding = new Padding(16, 10, 16, 10), Margin = new Padding(0, 0, 0, 10) };
        panel.Controls.Add(new Label { Text = title, Left = 16, Top = 9, Width = 400, Height = 27, ForeColor = TextColor, Font = new Font("Microsoft YaHei UI", 10, FontStyle.Bold) });
        panel.Controls.Add(new Label { Text = description, Left = 16, Top = 34, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Width = panel.Width - 32, Height = 23, ForeColor = MutedColor });
        box.SetBounds(16, 64, panel.Width - 160, 31);
        box.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
        box.ReadOnly = true;
        box.BackColor = Color.FromArgb(12, 23, 37);
        box.ForeColor = TextColor;
        box.BorderStyle = BorderStyle.FixedSingle;
        panel.Controls.Add(box);
        StyleButton(copy, buttonText, true, 126);
        copy.SetBounds(panel.Width - 140, 61, 126, 34);
        copy.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        copy.Enabled = false;
        panel.Controls.Add(copy);
        panel.Resize += (_, _) =>
        {
            foreach (Control control in panel.Controls)
                if (control is Label label && label.Top == 34) label.Width = panel.ClientSize.Width - 32;
        };
        return panel;
    }

    private static void StyleButton(Button button, string text, bool primary, int width)
    {
        button.Text = text;
        button.Width = width;
        button.Height = 36;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = primary ? 0 : 1;
        button.FlatAppearance.BorderColor = Color.FromArgb(60, 82, 106);
        button.BackColor = primary ? Accent : PanelColor;
        button.ForeColor = primary ? Color.FromArgb(7, 21, 30) : TextColor;
        button.Margin = new Padding(7, 2, 0, 0);
        button.Cursor = Cursors.Hand;
    }

    private async Task StartBridgeAsync()
    {
        if (_busy || _bridge is not null || _ip.SelectedItem is not string ip) return;
        _busy = true;
        _start.Enabled = false;
        _ip.Enabled = false;
        _status.Text = "正在启动本地服务和 HTTPS…";
        try
        {
            var bridge = new BridgeServer(ip);
            PersistentSettings.SavePreferredIp(ip);
            await bridge.StartAsync();
            if (_closeInProgress)
            {
                await bridge.DisposeAsync();
                return;
            }
            _bridge = bridge;
            _phoneUrl.Text = bridge.PhoneUrl;
            _obsUrl.Text = bridge.ObsUrl;
            _copyPhone.Enabled = true;
            _copyObs.Enabled = true;
            _openDashboard.Enabled = true;
            _stop.Enabled = true;
            _status.Text = "服务已启动。若 Windows 防火墙弹窗，请允许专用网络；手机首次打开链接时确认本地证书。";
            _timer.Start();
            try
            {
                var profileFolder = Path.Combine(PersistentSettings.DataFolder, "WebView2");
                Directory.CreateDirectory(profileFolder);
                var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profileFolder);
                await _livePreview.EnsureCoreWebView2Async(environment);
                _livePreview.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _livePreview.Source = new Uri(bridge.ObsUrl);
                _preview.Visible = false;
                _livePreview.Visible = true;
            }
            catch
            {
                _livePreview.Visible = false;
                _preview.Visible = true;
                _status.Text += " 实时预览不可用，已使用低帧率预览。";
            }
        }
        catch (Exception error)
        {
            if (!_closeInProgress)
            {
                _status.Text = "启动失败：" + error.Message;
                _start.Enabled = true;
                _ip.Enabled = true;
            }
        }
        finally { _busy = false; }
    }

    private async Task StopBridgeAsync()
    {
        if (_busy || _bridge is null) return;
        _busy = true;
        _timer.Stop();
        _stop.Enabled = false;
        _status.Text = "正在停止…";
        try
        {
            await _bridge.DisposeAsync();
            _bridge = null;
            _phoneUrl.Clear();
            _obsUrl.Clear();
            _livePreview.Visible = false;
            if (_livePreview.CoreWebView2 is not null) _livePreview.CoreWebView2.Navigate("about:blank");
            _preview.Visible = true;
            _preview.Image?.Dispose();
            _preview.Image = null;
            _copyPhone.Enabled = false;
            _copyObs.Enabled = false;
            _openDashboard.Enabled = false;
            _start.Enabled = true;
            _ip.Enabled = true;
            _status.Text = "已停止。";
        }
        catch (Exception error) { _status.Text = "停止失败：" + error.Message; }
        finally { _busy = false; }
    }

    private async Task PollAsync()
    {
        var bridge = _bridge;
        if (_polling || bridge is null) return;
        _polling = true;
        try
        {
            var json = await _http.GetStringAsync(bridge.StatusUrl);
            if (!ReferenceEquals(_bridge, bridge)) return;
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var active = root.GetProperty("active").GetBoolean();
            _status.Text = active
                ? $"手机已连接 · WebRTC 观看端 {root.GetProperty("webrtcViewers").GetInt32()} · JPEG 缩略图 {root.GetProperty("frameCount").GetInt64()} 帧"
                : "服务已启动，等待手机发送画面。";
            if (active && !_livePreview.Visible)
            {
                using var stream = await _http.GetStreamAsync(bridge.SnapshotUrl);
                if (!ReferenceEquals(_bridge, bridge)) return;
                using var loaded = Image.FromStream(stream);
                var next = new Bitmap(loaded);
                var previous = _preview.Image;
                _preview.Image = next;
                previous?.Dispose();
            }
            else if (_preview.Image is not null)
            {
                var previous = _preview.Image;
                _preview.Image = null;
                previous.Dispose();
            }
        }
        catch (Exception error) { _status.Text = "状态读取失败：" + error.Message; }
        finally { _polling = false; }
    }

    private void OpenDashboard()
    {
        if (_bridge is not null) Process.Start(new ProcessStartInfo(_bridge.DashboardUrl) { UseShellExecute = true });
    }

    private void Copy(TextBox box)
    {
        if (!string.IsNullOrEmpty(box.Text))
        {
            Clipboard.SetText(box.Text);
            _status.Text = "地址已复制到剪贴板。";
        }
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        if (_closeReady)
        {
            base.OnFormClosing(e);
            return;
        }
        e.Cancel = true;
        if (_closeInProgress) return;
        _closeInProgress = true;
        _timer.Stop();
        _start.Enabled = false;
        _stop.Enabled = false;
        _status.Text = "正在关闭服务…";
        try
        {
            await Task.WhenAll(_startTask, _stopTask);
            if (_bridge is not null) await _bridge.DisposeAsync();
            _bridge = null;
        }
        catch (Exception error) { Debug.WriteLine("Shutdown failed: " + error); }
        finally
        {
            _closeReady = true;
            if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(Close));
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Dispose();
        _http.Dispose();
        _preview.Image?.Dispose();
        base.OnFormClosed(e);
    }
}
